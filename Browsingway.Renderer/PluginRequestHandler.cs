using Browsingway.Common;
using CefSharp;
using CefSharp.Handler;
using System.Net;

namespace Browsingway.Renderer;

/// <summary>
/// Own content that a plugin passes directly. Exactly one of them is set.
/// </summary>
internal sealed record PluginContent(string? Html, string? Folder);

/// <summary>
/// Handles requests of web contents that belong to other plugins and serves their own content.
/// </summary>
internal class PluginRequestHandler : RequestHandler
{
	private readonly ContentHandler _contentHandler;
	private readonly ContentHandler _noContentHandler = new(() => null);

	/// <param name="getContent">Gets the current content, null if it only shows websites.</param>
	public PluginRequestHandler(Func<PluginContent?> getContent)
	{
		_contentHandler = new ContentHandler(getContent);
	}

	protected override bool OnBeforeBrowse(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, bool userGesture, bool isRedirect)
	{
		// No access to local files and pages of Chromium itself
		return frame.IsMain && !(request.Url.StartsWith("https://") || request.Url.StartsWith("http://") || request.Url == "about:blank");
	}

	protected override IResourceRequestHandler? GetResourceRequestHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request,
		bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling)
	{
		if (!request.Url.StartsWith(PluginContentConstants.Address, StringComparison.OrdinalIgnoreCase)) return null;

		// Websites that are opened or embedded by the plugin must not read its files, e.g. as a script
		bool isOwnRequest = (isNavigation && frame.IsMain) || UrlFilter.IsSameOrigin(requestInitiator, PluginContentConstants.Address);
		return isOwnRequest ? _contentHandler : _noContentHandler;
	}

	private class ContentHandler(Func<PluginContent?> getContent) : ResourceRequestHandler
	{
		protected override IResourceHandler GetResourceHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request)
		{
			try
			{
				string path = Uri.UnescapeDataString(new Uri(request.Url).AbsolutePath).TrimStart('/');
				PluginContent? content = getContent();
				if (content?.Html != null && path.Length == 0)
				{
					return ResourceHandler.FromString(content.Html, mimeType: "text/html");
				}

				if (content?.Folder != null && GetFile(content.Folder, path.Length == 0 ? "index.html" : path) is { } file)
				{
					string mimeType = Cef.GetMimeType(Path.GetExtension(file));
					return ResourceHandler.FromStream(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), mimeType, true);
				}
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
			{
				Console.WriteLine($"Could not read content: {e.Message}");
			}

			return ResourceHandler.ForErrorMessage("Not found", HttpStatusCode.NotFound);
		}

		/// <summary>
		/// Gets the full path of a file, or null if it doesn't exist or is not inside of the folder.
		/// </summary>
		private static string? GetFile(string folder, string path)
		{
			// The separator at the end matters: C:\web must not give access to C:\web-secret
			string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
			string file = Path.GetFullPath(Path.Combine(root, path));
			return file.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(file) ? file : null;
		}
	}
}