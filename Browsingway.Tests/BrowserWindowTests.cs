using Browsingway.Common.Ipc;
using Browsingway.DevSupport;
using Browsingway.Interop;
using Browsingway.Services;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Browsingway.Tests;

/// <summary>
/// Uses the real browser window and the real renderer with simulated mouse and keyboard input.
/// </summary>
[Collection(UiCollection.Name)]
public sealed unsafe partial class BrowserWindowTests : IDisposable
{
	private const string AnimatedPage =
		"""
		<title>0</title><body style="background: white"><script>
			let frames = 0, seconds = 0;
			(function frame() { if (++frames % 5 == 0) fetch('/frame'); requestAnimationFrame(frame); })();
			setInterval(() => { document.title = ++seconds; fetch('/timer'); }, 200);
		</script>
		""";

	private readonly RendererFixture _fixture;
	private readonly TestServer _server = new();
	private readonly FakeDalamud _dalamud;
	private readonly GameEnvTracker _environment;
	private readonly OverlayManager _overlays;
	private readonly BrowserWindow _window;

	private Vector2 _windowSize = new(800, 600);
	private Vector2 _windowPos;
	private bool _isDrawn = true;

	public BrowserWindowTests(RendererFixture fixture)
	{
		_fixture = fixture;
		_dalamud = new FakeDalamud((nint)fixture.Graphics.Device);
		_environment = new GameEnvTracker(_dalamud.Services, new ActManager(_dalamud.Services));
		_overlays = new OverlayManager(_dalamud.Services, fixture.RenderProcess, DevPaths.PluginDir, new WindowSystem("Tests"), _environment);
		_window = new BrowserWindow(_dalamud.Services, _overlays, fixture.RenderProcess, new Configuration { Version = 1 }, DevPaths.PluginDir);
		fixture.Rpc.RendererReady += OnRendererReady;
	}

	public void Dispose()
	{
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddMouseButtonEvent(0, false);
		io.AddMousePosEvent(1500, 900);
		_isDrawn = true;
		for (int i = 0; i < 3; i++) Frame();

		_fixture.Rpc.RendererReady -= OnRendererReady;
		_window.Dispose();
		_overlays.Dispose();
		_environment.Dispose();
		_server.Dispose();
	}

	// Same as in the plugin
	private void OnRendererReady(RendererReadyMessage _) => _dalamud.Services.Framework.RunOnFrameworkThread(_overlays.SyncNow);

	#region Tabs

	[RendererFact]
	public void StartsWithAnOpaqueBlankPage()
	{
		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Texture != null, "the first tab is painted");

		Assert.Equal(0xFFu, ReadPixel(_window.ActiveTab.Texture!) >> 24);
	}

	[RendererFact]
	public void PagesWithoutBackgroundAreWhite()
	{
		_server.Page("/plain", "<title>plain</title>text");
		Open("/plain", "plain");
		Run(0.3);

		Assert.Equal(0xFFFFFFFFu, ReadPixel(_window.ActiveTab.Texture!));
	}

	[RendererFact]
	public void TitleChangesDontSwitchTabs()
	{
		_server.Page("/animated", AnimatedPage).Page("/other", "<title>other</title>");
		Open("/animated", "1");
		BrowserTab other = OpenInNewTab("/other", "other");
		int timer = _server.Hits("/timer");

		WaitUntil(() => _server.Hits("/timer") > timer + 2, "the title changed in the background");

		Assert.Same(other, _window.ActiveTab);
	}

	[RendererFact]
	public void ClosingAnotherTabKeepsTheSelection()
	{
		_server.Page("/first", "<title>first</title>").Page("/other", "<title>other</title>");
		Run(0.1);
		OpenInNewTab("/first", "first");
		BrowserTab other = OpenInNewTab("/other", "other");

		_window.CloseTab(0);
		Run(0.1);

		Assert.Equal(2, _window.Tabs.Count);
		Assert.Same(other, _window.ActiveTab);
	}

	[RendererFact]
	public void PlusSelectsAnExistingNewTab()
	{
		_server.Page("/page", "<title>page</title>");
		Open("/page", "page");
		BrowserTab page = _window.ActiveTab;
		_window.AddTab();
		Run(0.1);
		BrowserTab newTab = _window.ActiveTab;
		Assert.NotSame(page, newTab);

		_window.SelectTab(page);
		Run(0.1);
		Assert.Same(page, _window.ActiveTab);
		_window.AddTab();
		Run(0.1);

		Assert.Equal(2, _window.Tabs.Count);
		Assert.Same(newTab, _window.ActiveTab);
	}

	[RendererFact]
	public void LinksToNewWindowsOpenATab()
	{
		_server.Page("/links", "<title>links</title><a href='/target' target='_blank' style='display: block; height: 300px'>link</a>")
			.Page("/target", "<title>target</title>");
		Open("/links", "links");
		Run(0.3);

		MoveMouse(50, 50);
		Click();

		WaitUntil(() => _window.ActiveTab.Name == "target", "the link is open in a tab");
		Assert.Equal(2, _window.Tabs.Count);
		Assert.Equal(0, CountNativeWindows());
	}

	[RendererFact]
	public void ResetTabsLoseTitleAndFavicon()
	{
		_server.Page("/icon", "<link rel='icon' href='/icon.png'><title>icon</title>");
		Open("/icon", "icon");
		WaitUntil(() => _window.ActiveTab.FaviconTexture != null, "the favicon is loaded");

		_window.CloseAllTabs();
		Run(0.5);

		Assert.Equal("New Tab", Assert.Single(_window.Tabs).Name);
		Assert.Null(_window.ActiveTab.FaviconTexture);
		Assert.Equal(0, _dalamud.LivingTextures);
	}

	[RendererFact]
	public void InPageNavigationKeepsTitleAndFavicon()
	{
		_server.Page("/app", "<link rel='icon' href='/icon.png'><title>app</title><script>setTimeout(() => history.pushState({}, '', '/app/inside'), 1000)</script>");
		Open("/app", "app");

		WaitUntil(() => _window.ActiveTab.Url == _server.Url("/app/inside"), "the page navigated");
		Run(0.5);

		Assert.Equal("app", _window.ActiveTab.Name);
		Assert.NotNull(_window.ActiveTab.FaviconTexture);
	}

	[RendererFact]
	public void GoingBackToABlankPageResetsTheAddress()
	{
		_server.Page("/page", "<title>page</title>");
		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Texture != null, "the blank page is open");
		Open("/page", "page");

		_overlays.GoBack(_window.ActiveTab.OverlayGuid);

		WaitUntil(() => _window.ActiveTab.Url == "about:blank", "the address is updated");
		Assert.Equal("New Tab", _window.ActiveTab.Name);
	}

	#endregion

	#region Painting

	[RendererFact]
	public void BackgroundTabsArePausedButKeepRunning()
	{
		_server.Page("/animated", AnimatedPage);
		Open("/animated", "1");
		WaitUntil(() => _server.Hits("/frame") > 0, "the page is animated");
		_window.AddTab();
		Run(0.6);

		int frames = _server.Hits("/frame");
		int timer = _server.Hits("/timer");
		WaitUntil(() => _server.Hits("/timer") > timer + 1, "the page is still running");

		Assert.InRange(_server.Hits("/frame"), frames, frames + 1);
	}

	[RendererFact]
	public void ClosedBrowserIsPausedAndMuted()
	{
		_server.Page("/animated", AnimatedPage);
		Open("/animated", "1");
		Assert.False(_overlays.ActiveConfigs[_window.ActiveTab.OverlayGuid].Muted);

		_window.OnClose();
		_isDrawn = false;
		Run(0.6);
		int frames = _server.Hits("/frame");
		Run(0.5);
		Assert.True(_overlays.ActiveConfigs[_window.ActiveTab.OverlayGuid].Muted);
		Assert.InRange(_server.Hits("/frame"), frames, frames + 1);

		_isDrawn = true;
		WaitUntil(() => _server.Hits("/frame") > frames + 2, "the page is animated again");
		Assert.False(_overlays.ActiveConfigs[_window.ActiveTab.OverlayGuid].Muted);
	}

	[RendererFact]
	public void ResizingNeverShowsBlankTextures()
	{
		_server.Page("/white", "<title>white</title><body style='background: white'>");
		Open("/white", "white");
		WaitUntil(() => ReadPixel(_window.ActiveTab.Texture!) == 0xFFFFFFFF, "the page is painted");
		Guid guid = _window.ActiveTab.OverlayGuid;

		int announced = 0;
		ConcurrentQueue<string> blank = new();
		void OnTexture(UpdateTextureMessage msg)
		{
			if (new Guid(msg.Guid.Span) != guid) return;

			// Look at it right away, blank textures get painted moments later
			using ImGuiSharedTexture texture = new((TerraFX.Interop.Windows.HANDLE)msg.TextureHandle);
			announced++;
			uint pixel = ReadPixel(texture);
			if (pixel != 0xFFFFFFFF) blank.Enqueue($"{pixel:X8}");
		}

		_fixture.Rpc.UpdateTexture += OnTexture;
		for (int i = 0; i < 60; i++)
		{
			_windowSize -= new Vector2(4, 2);
			Run(0.015);
		}

		WaitUntil(() => _window.ActiveTab.Texture!.Size.X < _windowSize.X, "the texture has the final size");
		_fixture.Rpc.UpdateTexture -= OnTexture;

		Assert.True(announced > 0);
		Assert.Empty(blank);
	}

	[RendererFact]
	public void RecoversFromARendererCrash()
	{
		_server.Page("/page", "<title>page</title>");
		Open("/page", "page");
		ImGuiSharedTexture? oldTexture = _window.ActiveTab.Texture;

		_fixture.RenderProcess.Process.Kill(true);

		WaitUntil(() => _window.ActiveTab.Texture != oldTexture && _server.Hits("/page") == 2, "the page is back", 25);
	}

	#endregion

	#region Input

	[RendererFact]
	public void DraggingInThePageStaysInThePage()
	{
		_server.Page("/mouse", "<title>mouse</title><body style='background: white'>text<script>for (const e of ['mousedown', 'mouseup']) addEventListener(e, () => fetch('/' + e))</script>");
		Open("/mouse", "mouse");
		Run(0.3);
		Vector2 windowPos = _windowPos;

		MoveMouse(200, 200);
		ImGui.GetIO().AddMouseButtonEvent(0, true);
		Run(0.05);
		for (int x = 200; x < 1200; x += 50)
		{
			MoveMouse(x, 200);
		}

		ImGui.GetIO().AddMouseButtonEvent(0, false);

		WaitUntil(() => _server.Hits("/mouseup") == 1, "the page gets the mouse-up from outside of the window");
		Run(0.05);
		Assert.Equal(1, _server.Hits("/mousedown"));
		Assert.Equal(windowPos, _windowPos);
		Assert.False(_window.IsMouseInContent);
	}

	[RendererFact]
	public void TextCanBeSelectedByDragging()
	{
		_server.Page("/text",
			"""
			<title>text</title><body style="background: white; font-size: 40px">Selectable text<script>
				addEventListener('mouseup', () => setTimeout(() => { if (getSelection().toString().length > 3) fetch('/selected') }, 50));
			</script>
			""");
		Open("/text", "text");
		Run(0.3);

		MoveMouse(20, 40);
		Run(0.1);
		ImGui.GetIO().AddMouseButtonEvent(0, true);
		Run(0.05);
		for (int x = 20; x < 400; x += 20)
		{
			MoveMouse(x, 40);
		}

		ImGui.GetIO().AddMouseButtonEvent(0, false);

		WaitUntil(() => _server.Hits("/selected") == 1, "text is selected");
	}

	[RendererFact]
	public void KeyboardIsOnlyCapturedWhileTheWindowIsDrawn()
	{
		_server.Page("/keys", "<title>keys</title><body style='background: white'>text<script>addEventListener('keydown', () => fetch('/keydown'))</script>");
		Open("/keys", "keys");
		Run(0.3);

		Assert.False(PressKey());
		MoveMouse(200, 200);
		Click();
		Assert.True(PressKey());
		WaitUntil(() => _server.Hits("/keydown") == 1, "the page gets the key");

		_isDrawn = false;
		Run(0.1);
		Assert.False(PressKey());
	}

	#endregion

	private void Open(string path, string title)
	{
		Run(0.05);
		_window.NavigateCurrentTab(_server.Url(path));
		WaitUntil(() => _window.ActiveTab.Name == title && _window.ActiveTab.Texture != null, $"{path} is open");
	}

	private BrowserTab OpenInNewTab(string path, string title)
	{
		_window.OpenTab(_server.Url(path), "");
		WaitUntil(() => _window.ActiveTab.Name == title && _window.ActiveTab.Texture != null, $"{path} is open");
		return _window.ActiveTab;
	}

	private uint ReadPixel(ImGuiSharedTexture texture) => _fixture.Graphics.ReadPixel(texture, 300, 300);

	private void MoveMouse(float x, float y)
	{
		ImGui.GetIO().AddMousePosEvent(_window.ContentPos.X + x, _window.ContentPos.Y + y);
		Run(0.02);
	}

	private void Click()
	{
		Run(0.1);
		ImGui.GetIO().AddMouseButtonEvent(0, true);
		Run(0.05);
		ImGui.GetIO().AddMouseButtonEvent(0, false);
		Run(0.05);
	}

	private bool PressKey() => _window.WndProcMessage(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled;

	private void WaitUntil(Func<bool> condition, string description, int seconds = 10) => _fixture.WaitUntil(condition, description, seconds, Frame);
	private void Run(double seconds) => _fixture.Run(seconds, Frame);

	private void Frame()
	{
		_dalamud.Update();
		ImGui.NewFrame();
		if (_isDrawn)
		{
			ImGui.SetNextWindowPos(new Vector2(100, 100), ImGuiCond.FirstUseEver);
			ImGui.SetNextWindowSize(_windowSize);
			ImGui.Begin("Browser test");
			_window.Draw();
			_windowPos = ImGui.GetWindowPos();
			ImGui.End();
		}

		ImGui.EndFrame();
	}

	private static uint s_rendererId;
	private static int s_nativeWindows;

	private int CountNativeWindows()
	{
		s_rendererId = (uint)_fixture.RenderProcess.Process.Id;
		s_nativeWindows = 0;
		EnumWindows(&OnWindow, 0);
		return s_nativeWindows;
	}

	[UnmanagedCallersOnly]
	private static int OnWindow(nint window, nint _)
	{
		GetWindowThreadProcessId(window, out uint processId);
		if (processId == s_rendererId && IsWindowVisible(window) != 0) s_nativeWindows++;
		return 1;
	}

	[LibraryImport("user32.dll")]
	private static partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint param);

	[LibraryImport("user32.dll")]
	private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

	[LibraryImport("user32.dll")]
	private static partial int IsWindowVisible(nint window);
}
