using CefSharp;
using CefSharp.OffScreen;
using System.Text.Json;
using Size = System.Drawing.Size;

namespace Browsingway.Renderer;

/// <summary>
/// Downloads and decodes favicons.
/// Images from websites are untrusted, so Chromium does both. Decoding happens in a hidden page and therefore in another
/// process, but CefSharp doesn't support Chromium's sandbox. The result is a small image of a fixed size, nothing else is
/// passed to the game.
/// </summary>
internal static class FaviconLoader
{
	/// <summary>Width and height of all favicons.</summary>
	public const int IconSize = 32;

	private const int MaxFileSize = 1024 * 1024;
	private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(10);
	private static readonly TimeSpan DecodeTimeout = TimeSpan.FromSeconds(5);

	private static readonly SemaphoreSlim _decoderLock = new(1, 1);
	private static ChromiumWebBrowser? _decoder;

	/// <summary>
	/// Loads a favicon as RGBA pixels. Returns null if it can't be used.
	/// </summary>
	public static async Task<byte[]?> LoadAsync(ChromiumWebBrowser browser, string url)
	{
		if (url.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
		{
			return url.Length <= MaxFileSize ? await DecodeAsync(url) : null;
		}

		if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
		{
			return null;
		}

		Download? download = await DownloadAsync(browser, url);
		if (download == null)
		{
			return null;
		}

		// Chromium detects all types but SVG on its own
		string type = download.MimeType.Contains("svg", StringComparison.OrdinalIgnoreCase) ? "image/svg+xml" : "image/png";
		return await DecodeAsync($"data:{type};base64,{Convert.ToBase64String(download.Data)}");
	}

	private static async Task<Download?> DownloadAsync(ChromiumWebBrowser browser, string url)
	{
		DownloadClient client = new();

		// Requests can only be created on this thread
		using IUrlRequest urlRequest = await Cef.UIThreadTaskFactory.StartNew(() =>
		{
			// Uses cache, cookies and proxy settings of the page
			using IFrame frame = browser.GetMainFrame();
			IRequest request = frame.CreateRequest(false);
			request.Url = url;
			request.Method = "GET";
			request.Flags = UrlRequestFlags.AllowStoredCredentials;
			return frame.CreateUrlRequest(request, client);
		});

		return await client.Result.WaitAsync(DownloadTimeout);
	}

	private static async Task<byte[]?> DecodeAsync(string dataUrl)
	{
		await _decoderLock.WaitAsync();
		try
		{
			_decoder ??= await CreateDecoderAsync();

			// SVGs may not have a size
			string script = $$"""
				const size = {{IconSize}};
				const image = new Image();
				await new Promise((resolve, reject) => {
					image.onload = resolve;
					image.onerror = () => reject('Not an image');
					image.src = {{JsonSerializer.Serialize(dataUrl)}};
				});
				const canvas = document.createElement('canvas');
				canvas.width = canvas.height = size;
				const context = canvas.getContext('2d');
				context.imageSmoothingQuality = 'high';
				const imageWidth = image.naturalWidth || size;
				const imageHeight = image.naturalHeight || size;
				const scale = size / Math.max(imageWidth, imageHeight);
				const width = imageWidth * scale;
				const height = imageHeight * scale;
				context.drawImage(image, (size - width) / 2, (size - height) / 2, width, height);
				return btoa(String.fromCharCode(...context.getImageData(0, 0, size, size).data));
				""";

			JavascriptResponse response = await _decoder.EvaluateScriptAsPromiseAsync(script, DecodeTimeout).WaitAsync(DecodeTimeout * 2);
			return response is { Success: true, Result: string pixels } ? Convert.FromBase64String(pixels) : null;
		}
		catch
		{
			// The page doesn't respond anymore or its process crashed. Start over with the next icon.
			_decoder?.Dispose();
			_decoder = null;
			throw;
		}
		finally
		{
			_decoderLock.Release();
		}
	}

	private static async Task<ChromiumWebBrowser> CreateDecoderAsync()
	{
		// Without a script Chromium would not create a script context
		ChromiumWebBrowser decoder = new("data:text/html,<title>Favicon decoder</title><script></script>") { Size = new Size(1, 1) };
		try
		{
			await decoder.WaitForInitialLoadAsync().WaitAsync(DecodeTimeout);
			decoder.GetBrowserHost().WasHidden(true);
			return decoder;
		}
		catch
		{
			decoder.Dispose();
			throw;
		}
	}

	private sealed record Download(byte[] Data, string MimeType);

	private sealed class DownloadClient : IUrlRequestClient
	{
		private readonly TaskCompletionSource<Download?> _result = new(TaskCreationOptions.RunContinuationsAsynchronously);
		private readonly MemoryStream _data = new();

		public Task<Download?> Result => _result.Task;

		public void OnDownloadData(IUrlRequest request, Stream data)
		{
			if (_result.Task.IsCompleted)
			{
				return;
			}

			if (_data.Length + data.Length > MaxFileSize)
			{
				_result.TrySetResult(null); // disposes the request, which cancels it
				return;
			}

			data.CopyTo(_data);
		}

		public void OnRequestComplete(IUrlRequest request)
		{
			bool success = request.RequestStatus == UrlRequestStatus.Success && request.Response?.StatusCode == 200;
			_result.TrySetResult(success ? new Download(_data.ToArray(), request.Response?.MimeType ?? "") : null);
		}

		public void OnDownloadProgress(IUrlRequest request, long current, long total)
		{
		}

		public void OnUploadProgress(IUrlRequest request, long current, long total)
		{
		}

		public bool GetAuthCredentials(bool isProxy, string host, int port, string realm, string scheme, IAuthCallback callback) => false;
	}
}
