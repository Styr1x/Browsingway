using CefSharp;
using CefSharp.Internals;
using CefSharp.OffScreen;

namespace Browsingway.Renderer;

/// <summary>
/// Raises messages of the page directly. CefSharp does that in a new task for every message: they could overtake each other,
/// and the frame that sent it may already be disposed.
/// </summary>
internal sealed class PageBrowser(string address, IRequestContext requestContext)
	: ChromiumWebBrowser(address, automaticallyCreateBrowser: false, requestContext: requestContext), IWebBrowserInternal
{
	public event EventHandler<JavascriptMessageReceivedEventArgs>? MessageReceived;

	void IWebBrowserInternal.SetJavascriptMessageReceived(JavascriptMessageReceivedEventArgs args) => MessageReceived?.Invoke(this, args);
}