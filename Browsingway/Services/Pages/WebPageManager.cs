using Browsingway.Common.Ipc;
using Browsingway.Interop;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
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
	private readonly Dictionary<Guid, WebPage> _pages = [];
	private readonly List<(int Frame, ImGuiSharedTexture Texture)> _texturesOfClosedPages = [];
	private volatile int _renderer;

	public WebPageManager(ServiceContainer services, RenderProcessManager renderProcessManager, OverlayManager overlayManager)
	{
		_services = services;
		_renderProcessManager = renderProcessManager;
		_overlayManager = overlayManager;
		_overlayManager.GetPageStates = () => _pages.Values.Select(p => p.GetState(_renderer));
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

		foreach ((_, ImGuiSharedTexture texture) in _pages.Values.SelectMany(p => p.Close()).Concat(_texturesOfClosedPages))
		{
			texture.Dispose();
		}

		_pages.Clear();
		_texturesOfClosedPages.Clear();
	}

	/// <param name="owner">Internal name of the plugin, its pages share cookies and storage.</param>
	public WebPage Create(string owner, WebPageOptions options)
	{
		WebPage page = new(_services, _renderProcessManager, owner, options, _overlayManager.RequestSync);
		_pages.Add(page.Id, page);
		_overlayManager.RequestSync();
		return page;
	}

	public WebPage? Find(Guid id) => _pages.GetValueOrDefault(id);

	public void Remove(WebPage page)
	{
		if (_pages.Remove(page.Id))
		{
			_texturesOfClosedPages.AddRange(page.Close());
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

		_texturesOfClosedPages.RemoveAll(old =>
		{
			bool isUnused = ImGui.GetFrameCount() - old.Frame > 3;
			if (isUnused) old.Texture.Dispose();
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