using Browsingway.Common.Ipc;
using System;
using System.Threading.Tasks;

namespace Browsingway.Common;

public class RendererRpc(string name) : RpcBase(name)
{
	// Declarative state sync
	public event Action<SyncWebContentsMessage>? SyncWebContents;

	// Imperative actions (user-triggered, not state)
	public event Action<NavigateMessage>? Navigate;
	public event Action<DebugMessage>? Debug;
	public event Action<MouseButtonMessage>? MouseButton;
	public event Action<KeyEventMessage>? KeyEvent;
	public event Action<GoBackMessage>? GoBack;
	public event Action<GoForwardMessage>? GoForward;
	public event Action<ReloadMessage>? Reload;
	public event Action<PluginContentMessage>? PluginContent;
	public event Action<ExecuteJsMessage>? ExecuteJs;
	public event Action<InsertTextMessage>? InsertText;

	// Calls to plugin
	public async Task RendererReady(bool bHasDxSharedTexturesSupport, IntPtr probeTextureHandle)
	{
		await SendCall(new RpcCall()
		{
			RendererReady = new RendererReadyMessage() { HasDxSharedTexturesSupport = bHasDxSharedTexturesSupport, ProbeTextureHandle = (ulong)probeTextureHandle }
		});
	}

	public async Task UpdateFrame(Guid id, IntPtr handle, FrameTransport transport = FrameTransport.SharedTexture, ulong bufferId = 0)
	{
		await SendCall(new RpcCall()
		{
			UpdateFrame = new UpdateFrameMessage() { Guid = id.ToByteArray(), Handle = (ulong)handle, Transport = transport, BufferId = bufferId }
		});
	}

	public async Task SetCursor(SetCursorMessage msg)
	{
		await SendCall(new RpcCall() { SetCursor = msg });
	}

	public async Task UrlChanged(Guid id, string url, string? title = null)
	{
		await SendCall(new RpcCall() { UrlChanged = new UrlChangedMessage() { Guid = id.ToByteArray(), Url = url, Title = title } });
	}

	public async Task Favicon(Guid id, int size, byte[] pixels)
	{
		await SendCall(new RpcCall() { Favicon = new FaviconMessage() { Guid = id.ToByteArray(), Size = size, Pixels = pixels } });
	}

	public async Task WebContentEvent(Guid id, string json)
	{
		await SendCall(new RpcCall() { WebContentEvent = new WebContentEventMessage() { Guid = id.ToByteArray(), Json = json } });
	}

	public async Task NavigationBlocked(Guid id, string url)
	{
		await SendCall(new RpcCall() { NavigationBlocked = new NavigationBlockedMessage() { Guid = id.ToByteArray(), Url = url } });
	}

	public async Task OpenTab(Guid id, string url, string pageUrl)
	{
		await SendCall(new RpcCall() { OpenTab = new OpenTabMessage() { Guid = id.ToByteArray(), Url = url, PageUrl = pageUrl } });
	}

	protected override void HandleCall(RpcCall call)
	{
		switch (call)
		{
			case { SyncWebContents: not null }:
				SyncWebContents?.Invoke(call.SyncWebContents);
				break;
			case { Navigate: not null }:
				Navigate?.Invoke(call.Navigate);
				break;
			case { Debug: not null }:
				Debug?.Invoke(call.Debug);
				break;
			case { MouseButton: not null }:
				MouseButton?.Invoke(call.MouseButton);
				break;
			case { KeyEvent: not null }:
				KeyEvent?.Invoke(call.KeyEvent);
				break;
			case { GoBack: not null }:
				GoBack?.Invoke(call.GoBack);
				break;
			case { GoForward: not null }:
				GoForward?.Invoke(call.GoForward);
				break;
			case { Reload: not null }:
				Reload?.Invoke(call.Reload);
				break;
			case { PluginContent: not null }:
				PluginContent?.Invoke(call.PluginContent);
				break;
			case { ExecuteJs: not null }:
				ExecuteJs?.Invoke(call.ExecuteJs);
				break;
			case { InsertText: not null }:
				InsertText?.Invoke(call.InsertText);
				break;
		}
	}
}