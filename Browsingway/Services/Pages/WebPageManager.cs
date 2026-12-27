using Browsingway.Common.Ipc;
using Browsingway.Interop;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin.Services;
using System.Text.Json.Nodes;
using TerraFX.Interop.Windows;

namespace Browsingway.Services.Pages;

/// <summary>
/// Manages all pages of other plugins.
/// </summary>
internal sealed class WebPageManager : IDisposable
{
	private readonly ServiceContainer _services;
	private readonly RenderProcessManager _renderProcessManager;
	private readonly OverlayManager _overlayManager;
	private readonly WindowSystem _windowSystem;
	private readonly string _pluginDir;
	private readonly Func<string, bool> _isAllowed;
	private readonly Dictionary<Guid, WebPage> _pages = [];

	// The current frame may still contain their textures
	private readonly List<(int Frame, IDisposable Object)> _closedObjects = [];
	private volatile int _renderer;

	/// <param name="isAllowed">Pages of plugins that are not allowed (yet) stay empty.</param>
	public WebPageManager(ServiceContainer services, RenderProcessManager renderProcessManager, OverlayManager overlayManager, WindowSystem windowSystem,
		string pluginDir, Func<string, bool> isAllowed)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_overlayManager = overlayManager;
		_windowSystem = windowSystem;
		_pluginDir = pluginDir;
		_isAllowed = isAllowed;
		_overlayManager.GetPageStates = () => _pages.Values.Where(p => _isAllowed(p.Owner)).Select(p => p.GetState(_renderer));
		_services.Framework.Update += OnFrameworkUpdate;
		_renderProcessManager.Crashed += OnRendererCrashed;

		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.RendererReady += OnRendererReady;
			_renderProcessManager.Rpc.UpdateTexture += OnUpdateTexture;
			_renderProcessManager.Rpc.SetCursor += OnSetCursor;
			_renderProcessManager.Rpc.PageEvent += OnPageEvent;
		}
	}

	public IReadOnlyCollection<WebPage> Pages => _pages.Values;

	public void Dispose()
	{
		_services.Framework.Update -= OnFrameworkUpdate;
		_renderProcessManager.Crashed -= OnRendererCrashed;
		_overlayManager.GetPageStates = null;
		if (_renderProcessManager.Rpc != null)
		{
			_renderProcessManager.Rpc.RendererReady -= OnRendererReady;
			_renderProcessManager.Rpc.UpdateTexture -= OnUpdateTexture;
			_renderProcessManager.Rpc.SetCursor -= OnSetCursor;
			_renderProcessManager.Rpc.PageEvent -= OnPageEvent;
		}

		foreach (WebPage page in _pages.Values.ToArray())
		{
			Remove(page);
		}

		foreach ((_, IDisposable closedObject) in _closedObjects)
		{
			closedObject.Dispose();
		}

		_closedObjects.Clear();
	}

	/// <param name="owner">Internal name of the plugin, its pages share cookies and storage.</param>
	public WebPage Create(string owner, WebPageOptions options)
	{
		WebPage page = new(_services, _renderProcessManager, owner, options, () =>
		{
			// The renderer doesn't know the page until then
			if (_isAllowed(owner)) _overlayManager.RequestSync();
		});
		_pages.Add(page.Id, page);
		UpdateWindow(page);
		_overlayManager.RequestSync();
		return page;
	}

	public void Update(WebPage page, WebPageOptions options)
	{
		page.Update(options);
		UpdateWindow(page);

		// The window decides about the size
		page.OnWindowResized();
	}

	/// <summary>
	/// Has to be called when the user has allowed a plugin to show web content.
	/// </summary>
	public void OnAllowed(string owner)
	{
		foreach (WebPage page in _pages.Values.Where(p => p.Owner == owner))
		{
			UpdateWindow(page);
		}

		_overlayManager.RequestSync();
	}

	private void UpdateWindow(WebPage page)
	{
		if (page.Options.Window is not { } options || !_isAllowed(page.Owner))
		{
			CloseWindow(page);
			return;
		}

		if (page.Window != null)
		{
			page.Window.Apply(options);
			return;
		}

		// The ID of the page is different every time, ImGui could never find the saved position again
		string? windowId = $"BrowsingwayPage-{page.Owner}-{page.Options.Name}";
		if (page.Options.Name.Length == 0 || _pages.Values.Any(p => p.Window?.WindowId == windowId))
		{
			windowId = null;
		}

		PageWindow window = new(_services, _renderProcessManager, page, options, _pluginDir, windowId);
		_windowSystem.AddWindow(window);
		page.SetWindow(window);
	}

	private void CloseWindow(WebPage page)
	{
		if (page.Window is not { } window) return;

		page.SetWindow(null);
		_windowSystem.RemoveWindow(window);
		_closedObjects.Add((ImGui.GetFrameCount(), window));
	}

	public WebPage? Find(Guid id) => _pages.GetValueOrDefault(id);

	public void Remove(WebPage page)
	{
		if (_pages.Remove(page.Id))
		{
			CloseWindow(page);
			_closedObjects.AddRange(page.Close().Select(t => (t.Frame, (IDisposable)t.Texture)));
			_overlayManager.RequestSync();
		}
	}

	public void RemoveAll(string owner)
	{
		foreach (WebPage page in _pages.Values.Where(p => p.Owner == owner).ToArray())
		{
			Remove(page);
		}
	}

	public WndProcResult HandleWndProc(WindowsMessage msg, ulong wParam, long lParam)
	{
		foreach (WebPage page in _pages.Values)
		{
			WndProcResult result = page.HandleWndProc(msg, wParam, lParam);
			if (result.Handled)
			{
				return result;
			}
		}

		return WndProcResult.NotHandled;
	}

	private void OnFrameworkUpdate(IFramework framework)
	{
		foreach (WebPage page in _pages.Values)
		{
			page.Tick();
		}

		_closedObjects.RemoveAll(old =>
		{
			bool isUnused = ImGui.GetFrameCount() - old.Frame > WebPage.FramesUntilTextureDisposal;
			if (isUnused) old.Object.Dispose();
			return isUnused;
		});
	}

	private void OnRendererReady(RendererReadyMessage msg) => Interlocked.Increment(ref _renderer);

	private void OnRendererCrashed(object? sender, EventArgs e)
	{
		_services.Framework.RunOnFrameworkThread(() =>
		{
			foreach (WebPage page in _pages.Values.ToArray())
			{
				page.RaiseEvent(new JsonObject { ["event"] = "restarted" });
			}
		});
	}

	private void OnUpdateTexture(UpdateTextureMessage msg) => RunForPage(msg.Guid, page => page.SetTexture((HANDLE)msg.TextureHandle));

	private void OnSetCursor(SetCursorMessage msg) => RunForPage(msg.Guid, page => page.SetCursor(msg.Cursor));

	private void OnPageEvent(PageEventMessage msg) => RunForPage(msg.Guid, page =>
	{
		if (JsonNode.Parse(msg.Json) is JsonObject data)
		{
			page.RaiseEvent(data);
		}
	});

	private void RunForPage(Memory<byte> guid, Action<WebPage> action)
	{
		Guid id = new(guid.Span);
		_services.Framework.RunOnFrameworkThread(() =>
		{
			if (_pages.TryGetValue(id, out WebPage? page))
			{
				action(page);
			}
		});
	}
}