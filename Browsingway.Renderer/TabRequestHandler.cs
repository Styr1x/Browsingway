using CefSharp;
using CefSharp.Handler;

namespace Browsingway.Renderer;

/// <summary>
/// Stops a browser tab from opening sites that are not allowed. This includes redirects.
/// </summary>
internal class TabRequestHandler(Func<string, bool> isAllowed) : RequestHandler
{
	public event EventHandler<string>? NavigationBlocked;

	protected override bool OnBeforeBrowse(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, bool userGesture, bool isRedirect)
	{
		// Embedded pages belong to the site that embeds them
		if (!frame.IsMain || isAllowed(request.Url))
		{
			return false;
		}

		NavigationBlocked?.Invoke(this, request.Url);
		return true;
	}
}