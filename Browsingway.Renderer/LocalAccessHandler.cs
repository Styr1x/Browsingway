using CefSharp;
using CefSharp.Handler;

namespace Browsingway.Renderer;

/// <summary>
/// Chromium asks the user before a website may connect to programs on the same PC or in the local network. Nobody can see that question here,
/// so we have to answer it. Overlays need it for ACT.
/// </summary>
internal class LocalAccessHandler(bool isAllowed) : PermissionHandler
{
	private const PermissionRequestType LocalAccess =
		PermissionRequestType.LocalNetworkAccess | PermissionRequestType.LocalNetwork | PermissionRequestType.LoopbackNetwork;

	protected override bool OnShowPermissionPrompt(IWebBrowser chromiumWebBrowser, IBrowser browser, ulong promptId, string requestingOrigin,
		PermissionRequestType requestedPermissions, IPermissionPromptCallback callback)
	{
		if ((requestedPermissions & ~LocalAccess) != 0)
		{
			// Something else, e.g. the location
			return false;
		}

		callback.Continue(isAllowed ? PermissionRequestResult.Accept : PermissionRequestResult.Deny);
		return true;
	}
}