using Browsingway.Common.Ipc;
using Browsingway.Interop;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using System.Text.Json.Nodes;
using TerraFX.Interop.Windows;

namespace Browsingway.Services.PluginIpc;

/// <summary>
/// Manages the web contents of all other plugins.
/// </summary>
internal sealed class PluginWebContentManager : IDisposable
{
	private readonly ServiceContainer _services;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly OverlayManager _overlayManager;
	private readonly WindowSystem _windowSystem;
	private readonly string _pluginDir;
	private readonly Func<string, bool> _isAllowed;
	private readonly Dictionary<Guid, PluginWebContent> _webContents = [];

	// The current frame may still contain their textures
	private readonly List<(int Frame, IDisposable Object)> _closedObjects = [];
	private volatile int _renderer;

	/// <param name="isAllowed">Web contents of plugins that are not allowed (yet) stay empty.</param>
	public PluginWebContentManager(ServiceContainer services, RenderProcessManager renderProcessManager, OverlayManager overlayManager, WindowSystem windowSystem,
		string pluginDir, Func<string, bool> isAllowed)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_overlayManager = overlayManager;
		_windowSystem = windowSystem;
		_pluginDir = pluginDir;
		_isAllowed = isAllowed;
		_overlayManager.GetPluginWebContentStates = () => _webContents.Values.Where(p => _isAllowed(p.Owner)).Select(p => p.GetState(_renderer));
		_services.Framework.Update += OnFrameworkUpdate;
		_renderProcessManager.Crashed += OnRendererCrashed;

		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.RendererReady += OnRendererReady;
			_renderProcessManager.Rpc.UpdateTexture += OnUpdateTexture;
			_renderProcessManager.Rpc.SetCursor += OnSetCursor;
			_renderProcessManager.Rpc.WebContentEvent += OnWebContentEvent;
		}
	}

	public IReadOnlyCollection<PluginWebContent> All => _webContents.Values;

	public void Dispose()
	{
		_services.Framework.Update -= OnFrameworkUpdate;
		_renderProcessManager.Crashed -= OnRendererCrashed;
		_overlayManager.GetPluginWebContentStates = null;
		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.RendererReady -= OnRendererReady;
			_renderProcessManager.Rpc.UpdateTexture -= OnUpdateTexture;
			_renderProcessManager.Rpc.SetCursor -= OnSetCursor;
			_renderProcessManager.Rpc.WebContentEvent -= OnWebContentEvent;
		}

		foreach (PluginWebContent webContent in _webContents.Values.ToArray())
		{
			Remove(webContent);
		}

		foreach ((_, IDisposable closedObject) in _closedObjects)
		{
			closedObject.Dispose();
		}

		_closedObjects.Clear();
	}

	/// <param name="owner">Internal name of the plugin, its web contents share cookies and storage.</param>
	public PluginWebContent Create(string owner, PluginWebContentOptions options)
	{
		PluginWebContent webContent = new(_services, _renderProcessManager, owner, options, () =>
		{
			// The renderer doesn't know it until then
			if (_isAllowed(owner)) _overlayManager.RequestSync();
		});
		_webContents.Add(webContent.Id, webContent);
		UpdateWindow(webContent);
		_overlayManager.RequestSync();
		return webContent;
	}

	public void Update(PluginWebContent webContent, PluginWebContentOptions options)
	{
		webContent.Update(options);
		UpdateWindow(webContent);

		// The window decides about the size
		webContent.OnWindowResized();
	}

	/// <summary>
	/// Has to be called when the user has allowed a plugin to show web content.
	/// </summary>
	public void OnAllowed(string owner)
	{
		foreach (PluginWebContent webContent in _webContents.Values.Where(p => p.Owner == owner))
		{
			UpdateWindow(webContent);
		}

		_overlayManager.RequestSync();
	}

	private void UpdateWindow(PluginWebContent webContent)
	{
		if (webContent.Options.Window is not { } options || !_isAllowed(webContent.Owner))
		{
			CloseWindow(webContent);
			return;
		}

		if (webContent.Window != null)
		{
			webContent.Window.Apply(options);
			return;
		}

		// The ID is different every time, ImGui could never find the saved position again
		string? windowId = $"BrowsingwayWebContent-{webContent.Owner}-{webContent.Options.Name}";
		if (webContent.Options.Name.Length == 0 || _webContents.Values.Any(p => p.Window?.WindowId == windowId))
		{
			windowId = null;
		}

		PluginWebContentWindow window = new(_services, _renderProcessManager, webContent, options, _pluginDir, windowId);
		_windowSystem.AddWindow(window);
		webContent.SetWindow(window);
	}

	private void CloseWindow(PluginWebContent webContent)
	{
		if (webContent.Window is not { } window) return;

		webContent.SetWindow(null);
		_windowSystem.RemoveWindow(window);
		_closedObjects.Add((ImGui.GetFrameCount(), window));
	}

	public PluginWebContent? Find(Guid id) => _webContents.GetValueOrDefault(id);

	public void Remove(PluginWebContent webContent)
	{
		if (_webContents.Remove(webContent.Id))
		{
			CloseWindow(webContent);
			_closedObjects.AddRange(webContent.Close().Select(t => (t.Frame, (IDisposable)t.Texture)));
			_overlayManager.RequestSync();
		}
	}

	public void RemoveAll(string owner)
	{
		foreach (PluginWebContent webContent in _webContents.Values.Where(p => p.Owner == owner).ToArray())
		{
			Remove(webContent);
		}
	}

	public WndProcResult HandleWndProc(WindowsMessage msg, ulong wParam, long lParam)
	{
		foreach (PluginWebContent webContent in _webContents.Values)
		{
			WndProcResult result = webContent.HandleWndProc(msg, wParam, lParam);
			if (result.Handled)
			{
				return result;
			}
		}

		return WndProcResult.NotHandled;
	}

	private void OnFrameworkUpdate(IFramework framework)
	{
		foreach (PluginWebContent webContent in _webContents.Values)
		{
			webContent.Tick();
		}

		_closedObjects.RemoveAll(old =>
		{
			bool isUnused = ImGui.GetFrameCount() - old.Frame > PluginWebContent.FramesUntilTextureDisposal;
			if (isUnused) old.Object.Dispose();
			return isUnused;
		});
	}

	private void OnRendererReady(RendererReadyMessage msg) => Interlocked.Increment(ref _renderer);

	private void OnRendererCrashed(object? sender, EventArgs e)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			foreach (PluginWebContent webContent in _webContents.Values.ToArray())
			{
				webContent.RaiseEvent(new JsonObject { ["event"] = "restarted" });
			}
		});
	}

	private void OnUpdateTexture(UpdateTextureMessage msg) => RunForWebContent(msg.Guid, webContent => webContent.SetTexture((HANDLE)msg.TextureHandle));

	private void OnSetCursor(SetCursorMessage msg) => RunForWebContent(msg.Guid, webContent => webContent.SetCursor(msg.Cursor));

	private void OnWebContentEvent(WebContentEventMessage msg) => RunForWebContent(msg.Guid, webContent =>
	{
		if (JsonNode.Parse(msg.Json) is JsonObject data)
		{
			webContent.RaiseEvent(data);
		}
	});

	private void RunForWebContent(Memory<byte> guid, Action<PluginWebContent> action)
	{
		Guid id = new(guid.Span);
		_services.Framework.RunOnFrameworkThread(() =>
		{
			if (_webContents.TryGetValue(id, out PluginWebContent? webContent))
			{
				action(webContent);
			}
		});
	}
}