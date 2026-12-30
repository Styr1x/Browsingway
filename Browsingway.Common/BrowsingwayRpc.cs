using Browsingway.Common.Ipc;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Browsingway.Common;

public class BrowsingwayRpc(string name) : RpcBase(name)
{
	// Events from the renderer
	public event Action<SetCursorMessage>? SetCursor;
	public event Action<RendererReadyMessage>? RendererReady;
	public event Action<UpdateFrameMessage>? UpdateFrame;
	public event Action<UrlChangedMessage>? UrlChanged;
	public event Action<OpenTabMessage>? OpenTab;
	public event Action<FaviconMessage>? Favicon;
	public event Action<NavigationBlockedMessage>? NavigationBlocked;
	public event Action<WebContentEventMessage>? WebContentEvent;

	// Declarative state sync - sends the states of all web contents to renderer
	// allowedSites: the only sites browser tabs may open, null for no restriction
	public async Task SyncWebContents(IReadOnlyList<WebContentState> webContents, IReadOnlyList<string>? allowedSites = null,
		FrameTransport transport = FrameTransport.SharedTexture)
	{
		await SendCall(new RpcCall()
		{
			SyncWebContents = new SyncWebContentsMessage()
			{
				WebContents = webContents.ToList(), RestrictSites = allowedSites != null, AllowedSites = allowedSites?.ToList(), Transport = transport
			}
		});
	}

	// Imperative actions (user-triggered, not state)
	public async Task Navigate(Guid id, string url)
	{
		await SendCall(new RpcCall() { Navigate = new NavigateMessage() { Guid = id.ToByteArray(), Url = url } });
	}

	public async Task Debug(Guid id)
	{
		await SendCall(new RpcCall() { Debug = new DebugMessage() { Guid = id.ToByteArray() } });
	}

	public async Task MouseButton(MouseButtonMessage msg)
	{
		await SendCall(new RpcCall() { MouseButton = msg });
	}

	public async Task KeyEvent(Guid id, int msg, int wParam, int lParam)
	{
		await SendCall(new RpcCall() { KeyEvent = new KeyEventMessage() { Guid = id.ToByteArray(), Msg = msg, WParam = wParam, LParam = lParam } });
	}

	public async Task SetPluginContent(Guid id, string? html, string? folder)
	{
		await SendCall(new RpcCall() { PluginContent = new PluginContentMessage() { Guid = id.ToByteArray(), Html = html, Folder = folder } });
	}

	public async Task ExecuteJs(Guid id, string js)
	{
		await SendCall(new RpcCall() { ExecuteJs = new ExecuteJsMessage() { Guid = id.ToByteArray(), Js = js } });
	}

	public async Task InsertText(Guid id, string text)
	{
		await SendCall(new RpcCall() { InsertText = new InsertTextMessage() { Guid = id.ToByteArray(), Text = text } });
	}

	public async Task GoBack(Guid id)
	{
		await SendCall(new RpcCall() { GoBack = new GoBackMessage() { Guid = id.ToByteArray() } });
	}

	public async Task GoForward(Guid id)
	{
		await SendCall(new RpcCall() { GoForward = new GoForwardMessage() { Guid = id.ToByteArray() } });
	}

	public async Task Reload(Guid id, bool ignoreCache = false)
	{
		await SendCall(new RpcCall() { Reload = new ReloadMessage() { Guid = id.ToByteArray(), IgnoreCache = ignoreCache } });
	}

	protected override void HandleCall(RpcCall call)
	{
		switch (call)
		{
			case { SetCursor: not null }:
				SetCursor?.Invoke(call.SetCursor);
				break;
			case { RendererReady: not null }:
				RendererReady?.Invoke(call.RendererReady);
				break;
			case { UpdateFrame: not null }:
				UpdateFrame?.Invoke(call.UpdateFrame);
				break;
			case { UrlChanged: not null }:
				UrlChanged?.Invoke(call.UrlChanged);
				break;
			case { OpenTab: not null }:
				OpenTab?.Invoke(call.OpenTab);
				break;
			case { Favicon: not null }:
				Favicon?.Invoke(call.Favicon);
				break;
			case { NavigationBlocked: not null }:
				NavigationBlocked?.Invoke(call.NavigationBlocked);
				break;
			case { WebContentEvent: not null }:
				WebContentEvent?.Invoke(call.WebContentEvent);
				break;
		}
	}
}