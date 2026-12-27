using CefSharp;
using CefSharp.Handler;

namespace Browsingway.Renderer;

/// <summary>
/// Chromium asks the user before a website may connect to programs on the same PC or in the local network. Nobody can see that question here,
/// so we have to answer it. It never asks for http:// or for the endpoints of <see cref="CefHandler.Initialise"/>.
/// </summary>
internal class LocalAccessHandler(Func<string, bool> isAllowed) : PermissionHandler
{
	private const PermissionRequestType _localAccess =
		PermissionRequestType.LocalNetworkAccess | PermissionRequestType.LocalNetwork | PermissionRequestType.LoopbackNetwork;

	protected override bool OnShowPermissionPrompt(IWebBrowser chromiumWebBrowser, IBrowser browser, ulong promptId, string requestingOrigin,
		PermissionRequestType requestedPermissions, IPermissionPromptCallback callback)
	{
		if ((requestedPermissions & ~_localAccess) != 0)
		{
			// Something else, e.g. the location
			return false;
		}

		callback.Continue(isAllowed(requestingOrigin) ? PermissionRequestResult.Accept : PermissionRequestResult.Deny);
		return true;
	}
}
