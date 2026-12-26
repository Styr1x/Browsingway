using CefSharp;
using CefSharp.Handler;

namespace Browsingway.Renderer;

/// <summary>
/// Reports links to new windows instead of letting CEF open a native window outside of the game.
/// </summary>
internal class TabLifeSpanHandler : LifeSpanHandler
{
	public event EventHandler<string>? OpenTabRequested;

	protected override bool OnBeforePopup(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, string targetUrl, string targetFrameName,
		WindowOpenDisposition targetDisposition, bool userGesture, IPopupFeatures popupFeatures, IWindowInfo windowInfo,
		IBrowserSettings browserSettings, ref bool noJavascriptAccess, out IWebBrowser? newBrowser)
	{
		newBrowser = null;

		// Popups without a click are unwanted ones
		if (userGesture && !string.IsNullOrEmpty(targetUrl))
		{
			OpenTabRequested?.Invoke(this, targetUrl);
		}

		return true; // never create the native window
	}
}
