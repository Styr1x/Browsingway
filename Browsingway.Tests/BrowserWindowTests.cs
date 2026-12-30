using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using Browsingway.Interop;
using Browsingway.Services;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Collections.Concurrent;
using System.Numerics;
using VK = TerraFX.Interop.Windows.VK;

namespace Browsingway.Tests;

/// <summary>
/// Uses the real browser window and the real renderer with simulated mouse and keyboard input.
/// </summary>
public sealed class BrowserWindowTests : UiTest
{
	private const string _animatedPage =
		"""
		<title>0</title><body style="background: white"><script>
			let frames = 0, seconds = 0;
			(function frame() { if (++frames % 5 == 0) fetch('/frame'); requestAnimationFrame(frame); })();
			setInterval(() => { document.title = ++seconds; fetch('/timer'); }, 200);
		</script>
		""";

	private readonly List<string> _openedOutside = [];
	private readonly BrowserWindow _window;
	private Vector2 _windowSize = new(800, 600);
	private Vector2 _windowPos;
	private bool _isDrawn = true;

	public BrowserWindowTests(RendererFixture fixture) : base(fixture)
	{
		_window = new BrowserWindow(Dalamud.Services, Overlays, fixture.RenderProcess, Config, DevPaths.PluginDir, AllowedSites, _openedOutside.Add);
	}

	protected override void DisposeWindow() => _window.Dispose();
	protected override Vector2 ContentPos => _window.ContentPos;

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
		Server.Page("/plain", "<title>plain</title>text");
		Open("/plain", "plain");
		Run(0.3);

		Assert.Equal(0xFFFFFFFFu, ReadPixel(_window.ActiveTab.Texture!));
	}

	[RendererFact]
	public void TitleChangesDontSwitchTabs()
	{
		Server.Page("/animated", _animatedPage).Page("/other", "<title>other</title>");
		Open("/animated", "1");
		BrowserTab other = OpenInNewTab("/other", "other");
		int timer = Server.Hits("/timer");

		WaitUntil(() => Server.Hits("/timer") > timer + 2, "the title changed in the background");

		Assert.Same(other, _window.ActiveTab);
	}

	[RendererFact]
	public void ClosingAnotherTabKeepsTheSelection()
	{
		Server.Page("/first", "<title>first</title>").Page("/other", "<title>other</title>");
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
		Server.Page("/page", "<title>page</title>");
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
		Server.Page("/links", "<title>links</title><a href='/target' target='_blank' style='display: block; height: 300px'>link</a>")
			.Page("/target", "<title>target</title>");
		Open("/links", "links");
		Run(0.3);

		MoveMouse(50, 50);
		Click();

		WaitUntil(() => _window.ActiveTab.Name == "target", "the link is open in a tab");
		Assert.Equal(2, _window.Tabs.Count);
		Assert.Equal([], NativeWindows.GetTitles(Fixture.RenderProcess.Process.Id));
	}

	[RendererFact]
	public void LinksInOverlaysOpenInTheBrowser()
	{
		Server.Page("/overlay", "<a href='/target' target='_blank' style='display: block; height: 300px'>link</a>").Page("/target", "<title>target</title>");
		OverlayConfiguration overlay = new() { Name = "Overlay with link", Url = Server.Url("/overlay") };
		Overlays.AddOrUpdateOverlay(overlay);
		Overlays.SetOverlaySize(overlay.Guid, new Vector2(400, 300));
		WaitUntil(() => Server.Hits("/overlay") == 1, "the overlay is loaded");
		Run(0.5);
		Assert.False(_window.IsOpen);

		foreach ((MouseButton down, MouseButton up) in new[] { (MouseButton.Primary, MouseButton.None), (MouseButton.None, MouseButton.Primary) })
		{
			_ = Fixture.Rpc.MouseButton(new MouseButtonMessage { Guid = overlay.Guid.ToByteArray(), X = 50, Y = 50, Down = down, Up = up });
		}

		WaitUntil(() => _window.ActiveTab.Name == "target", "the link is open in the browser");
		Assert.True(_window.IsOpen);
		Assert.Equal([], NativeWindows.GetTitles(Fixture.RenderProcess.Process.Id));
	}

	/// <summary>
	/// Overlays open their settings that way and get notified about changes through the storage.
	/// </summary>
	[RendererFact]
	public void PagesOfAnOverlayShareItsStorage()
	{
		OverlayConfiguration overlay = OpenOverlayWithLink(Server.Url("/settings"));
		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Name == "from overlay", "the settings know the overlay");
		Assert.Same(overlay, _window.ActiveTab.Overlay);
		WaitUntil(() => Server.Hits("/changed-by-settings") == 1, "the overlay knows about the change");

		// Links inside of the settings
		MoveMouse(50, 50);
		Click();
		WaitUntil(() => _window.Tabs.Count == 2 && _window.ActiveTab.Name == "by-settings", "the second page has the same storage");
		Assert.Same(overlay, _window.ActiveTab.Overlay);

		// Back to a normal tab
		_window.CloseAllTabs();
		Run(0.3);
		Assert.Null(Assert.Single(_window.Tabs).Overlay);
		Open("/settings", "null");
	}

	[RendererFact]
	public void OtherSitesDontGetTheStorageOfAnOverlay()
	{
		OpenOverlayWithLink(Server.OtherUrl("/settings"));

		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Name == "null", "the other site is open");
		Assert.Null(_window.ActiveTab.Overlay);
	}

	[RendererFact]
	public void OverlaysCanBeOpenedInTheBrowser()
	{
		OverlayConfiguration overlay = OpenOverlayWithLink(null);
		Server.Page("/overlay", "<script>document.title = localStorage.getItem('test')</script>");
		WaitUntil(() => _window.Tabs.Count == 1, "the blank tab is open");
		overlay.Name = "Renamed";

		_window.OpenOverlay(overlay);

		WaitUntil(() => _window.ActiveTab.Name == "from overlay", "the page is open");
		Assert.Same(overlay, Assert.Single(_window.Tabs).Overlay);
		Assert.True(Directory.Exists(Path.Combine(Fixture.CacheDir, overlay.StorageName)));
		Assert.False(Directory.Exists(Path.Combine(Fixture.CacheDir, overlay.Name)));
	}

	/// <param name="target">The overlay is clicked if it is set.</param>
	private OverlayConfiguration OpenOverlayWithLink(string? target)
	{
		const string link = "<body style='margin: 0; background: white'><a href='{0}' target='_blank' style='display: block; height: 300px'>link</a>";
		Server.Page("/overlay", string.Format(link, target) +
				"<script>localStorage.setItem('test', 'from overlay'); onstorage = e => fetch('/changed-' + e.newValue); fetch('/overlay-ready')</script>")
			.Page("/settings", string.Format(link, "/settings2") +
				"<script>document.title = localStorage.getItem('test'); if (localStorage.getItem('test')) localStorage.setItem('test', 'by-settings')</script>")
			.Page("/settings2", "<script>document.title = localStorage.getItem('test')</script>");
		OverlayConfiguration overlay = new() { Name = "Overlay", Url = Server.Url("/overlay") };
		Overlays.AddOrUpdateOverlay(overlay);
		Overlays.SetOverlaySize(overlay.Guid, new Vector2(400, 300));
		WaitUntil(() => Server.Hits("/overlay-ready") == 1, "the overlay is loaded");
		Run(0.5);

		if (target != null)
		{
			foreach ((MouseButton down, MouseButton up) in new[] { (MouseButton.Primary, MouseButton.None), (MouseButton.None, MouseButton.Primary) })
			{
				_ = Fixture.Rpc.MouseButton(new MouseButtonMessage { Guid = overlay.Guid.ToByteArray(), X = 50, Y = 50, Down = down, Up = up });
			}
		}

		return overlay;
	}

	[RendererFact]
	public void OpenUrlReusesAnUnusedTab()
	{
		Server.Page("/first", "<title>first</title>").Page("/second", "<title>second</title>");
		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Texture != null, "the blank page is open");

		_window.OpenUrl(Server.Url("/first"));
		WaitUntil(() => _window.ActiveTab.Name == "first", "the first page is open");
		Assert.Single(_window.Tabs);

		_window.OpenUrl(Server.Url("/second"));
		WaitUntil(() => _window.ActiveTab.Name == "second", "the second page is open");
		Assert.Equal(["first", "second"], _window.Tabs.Select(t => t.Name));
		Assert.True(_window.IsOpen);
	}

	[RendererFact]
	public void OpenUrlWorksBeforeTheWindowWasEverOpen()
	{
		Server.Page("/first", "<title>first</title>");

		_window.OpenUrl(Server.Url("/first"));
		WaitUntil(() => _window.ActiveTab.Name == "first", "the page is open");

		Assert.Single(_window.Tabs);
	}

	[RendererFact]
	public void ResetTabsLoseTitleAndFavicon()
	{
		Server.File("/icon.png", "image/png", TestImages.Png).Page("/icon", "<link rel='icon' href='/icon.png'><title>icon</title>");
		Open("/icon", "icon");
		WaitUntil(() => _window.ActiveTab.FaviconTexture != null, "the favicon is loaded");

		_window.CloseAllTabs();
		Run(0.5);

		Assert.Equal("New Tab", Assert.Single(_window.Tabs).Name);
		Assert.Null(_window.ActiveTab.FaviconTexture);
		Assert.Equal(0, Dalamud.LivingTextures);
	}

	public static TheoryData<string, string, byte[]> FaviconFormats => new()
	{
		{ "/icon.png", "image/png", TestImages.Png },
		{ "/icon.ico", "image/x-icon", TestImages.Ico },
		{ "/icon.svg", "image/svg+xml", TestImages.Svg },
		{ "/wrong-type", "text/plain", TestImages.Png }
	};

	[RendererTheory]
	[MemberData(nameof(FaviconFormats))]
	public void FaviconsAreDecodedByTheRenderer(string path, string type, byte[] data)
	{
		Server.File(path, type, data);

		AssertRedFavicon($"<link rel='icon' href='{path}'>");
	}

	[RendererFact]
	public void EmbeddedFaviconsWork()
	{
		AssertRedFavicon($"<link rel='icon' href='data:image/png;base64,{TestImages.PngBase64}'>");
	}

	[RendererFact]
	public void UnusableFaviconsAreIgnored()
	{
		AddUnusableFavicons();
		Server.Page("/icon", "<link rel='icon' href='/broken.png'><link rel='icon' href='/large.png'><title>icon</title>");

		Open("/icon", "icon");
		WaitUntil(() => Server.Hits("/broken.png") > 0 && Server.Hits("/large.png") > 0, "all favicons were tried");
		Run(0.5);

		Assert.Null(_window.ActiveTab.FaviconTexture);
	}

	[RendererFact]
	public void UsableFaviconsAreFoundBetweenUnusableOnes()
	{
		// Chromium doesn't report them in a fixed order
		AddUnusableFavicons();
		Server.File("/good.png", "image/png", TestImages.Png);

		AssertRedFavicon("<link rel='icon' href='/broken.png'><link rel='icon' href='/good.png'><link rel='icon' href='/large.png'>");
	}

	private void AddUnusableFavicons()
	{
		byte[] tooLarge = new byte[3 * 1024 * 1024];
		TestImages.Png.CopyTo(tooLarge, 0);
		Server.File("/broken.png", "image/png", "not an image"u8.ToArray()).File("/large.png", "image/png", tooLarge);
	}

	private void AssertRedFavicon(string links)
	{
		FaviconMessage? favicon = null;
		void OnFavicon(FaviconMessage msg) => favicon = msg;
		Fixture.Rpc.Favicon += OnFavicon;
		Server.Page("/icon", links + "<title>icon</title>");
		Open("/icon", "icon");
		WaitUntil(() => _window.ActiveTab.FaviconTexture != null, "the favicon is displayed");
		Fixture.Rpc.Favicon -= OnFavicon;

		Assert.Equal(32, favicon!.Size);
		byte[] pixels = favicon.Pixels.ToArray();
		Assert.Equal(32 * 32 * 4, pixels.Length);
		Assert.Equal([255, 0, 0, 255], pixels[^4..]);
		Assert.Equal([255, 0, 0, 255], pixels[..4]);
	}

	[RendererFact]
	public void InPageNavigationKeepsTitleAndFavicon()
	{
		Server.File("/icon.png", "image/png", TestImages.Png).Page("/app", "<link rel='icon' href='/icon.png'><title>app</title><script>setTimeout(() => history.pushState({}, '', '/app/inside'), 1000)</script>");
		Open("/app", "app");

		WaitUntil(() => _window.ActiveTab.Url == Server.Url("/app/inside"), "the page navigated");
		Run(0.5);

		Assert.Equal("app", _window.ActiveTab.Name);
		Assert.NotNull(_window.ActiveTab.FaviconTexture);
	}

	[RendererFact]
	public void PagesWithoutFaviconDontKeepTheOldOne()
	{
		Server.File("/icon.png", "image/png", TestImages.Png).Page("/icon", "<link rel='icon' href='/icon.png'><title>icon</title>")
			.Page("/plain", "<link rel='icon' href='data:,'><title>plain</title>");
		Open("/icon", "icon");
		WaitUntil(() => _window.ActiveTab.VisibleFavicon != null, "the favicon is loaded");

		Open("/plain", "plain");
		Run(0.3);

		Assert.Null(_window.ActiveTab.VisibleFavicon);
	}

	[RendererFact]
	public void GoingBackToABlankPageResetsTheAddress()
	{
		Server.Page("/page", "<title>page</title>");
		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Texture != null, "the blank page is open");
		Open("/page", "page");

		Overlays.GoBack(_window.ActiveTab.OverlayGuid);

		WaitUntil(() => _window.ActiveTab.Url == "about:blank", "the address is updated");
		Assert.Equal("New Tab", _window.ActiveTab.Name);
	}

	#endregion

	#region Allowed sites

	[RendererFact]
	public void OtherSitesAreBlockedWithoutAnyRequest()
	{
		Restrict("example.com");
		Run(0.1);

		_window.NavigateCurrentTab(Server.Url("/page"));
		WaitUntil(() => _window.ActiveTab.BlockedUrl != null, "the page is blocked");
		Run(0.3);

		Assert.Equal(Server.Url("/page"), _window.ActiveTab.BlockedUrl);
		Assert.Equal(0, Server.Hits("/page"));
	}

	[RendererFact]
	public void RedirectsAndLinksToOtherSitesAreBlocked()
	{
		Server.Redirect("/redirect", Server.OtherUrl("/target"))
			.Page("/links", $"<title>links</title><script>setTimeout(() => location.href = '{Server.OtherUrl("/target")}', 300)</script>")
			.Page("/popup", $"<title>popup</title><a href='{Server.OtherUrl("/target")}' target='_blank' style='display: block; height: 300px'>link</a>");
		Restrict("localhost");
		Run(0.1);

		_window.NavigateCurrentTab(Server.Url("/redirect"));
		WaitUntil(() => _window.ActiveTab.BlockedUrl == Server.OtherUrl("/target"), "the redirect is blocked");
		Assert.Equal(1, Server.Hits("/redirect"));

		_window.NavigateCurrentTab(Server.Url("/links"));
		WaitUntil(() => _window.ActiveTab.BlockedUrl == Server.OtherUrl("/target"), "the script is blocked");

		Open("/popup", "popup");
		Run(0.5);
		MoveMouse(50, 50);
		Click();
		WaitUntil(() => _window.Tabs.Count == 2 && _window.ActiveTab.BlockedUrl == Server.OtherUrl("/target"), "the new tab is blocked");

		Assert.Equal(0, Server.Hits("/target"));
	}

	[RendererFact]
	public void AllowingASiteOpensItAndSavesIt()
	{
		Server.Page("/page", "<title>page</title>");
		Block("/page");

		_window.ResolveBlockedPage(_window.ActiveTab, BrowserWindow.BlockedPageChoice.Allow);

		WaitUntil(() => _window.ActiveTab.Name == "page", "the page is open");
		Assert.Contains("localhost", Config.AllowedSites);
		Assert.Equal(1, SavedConfigs);
	}

	[RendererFact]
	public void AllowingASiteUntilRestartIsNotSaved()
	{
		Server.Page("/page", "<title>page</title>");
		Block("/page");

		_window.ResolveBlockedPage(_window.ActiveTab, BrowserWindow.BlockedPageChoice.AllowUntilRestart);

		WaitUntil(() => _window.ActiveTab.Name == "page", "the page is open");
		Assert.Equal(["example.com"], Config.AllowedSites);
		Assert.Equal(0, SavedConfigs);
	}

	[RendererFact]
	public void OpeningInTheDefaultBrowserReturnsToThePageBefore()
	{
		Server.Page("/before", "<title>before</title><script>setInterval(() => document.title = 'before' + Date.now() % 2, 50)</script>");
		Restrict("localhost");
		Open("/before");
		string other = Server.OtherUrl("/other");

		_window.NavigateCurrentTab(other);
		WaitUntil(() => _window.ActiveTab.BlockedUrl != null, "the page is blocked");
		Run(0.3);
		Assert.Equal(other, _window.ActiveTab.Url);
		_window.ResolveBlockedPage(_window.ActiveTab, BrowserWindow.BlockedPageChoice.OpenInDefaultBrowser);

		Assert.Equal([other], _openedOutside);
		Assert.Equal(Server.Url("/before"), _window.ActiveTab.Url);
		Assert.StartsWith("before", _window.ActiveTab.Name);
		Assert.Equal(0, Server.Hits("/other"));
	}

	[RendererFact]
	public void BlockedSitesDontShowTheFaviconOfThePageBefore()
	{
		Server.File("/icon.png", "image/png", TestImages.Png).Page("/icon", "<link rel='icon' href='/icon.png'><title>icon</title>");
		Restrict("localhost");
		Open("/icon", "icon");
		WaitUntil(() => _window.ActiveTab.VisibleFavicon != null, "the favicon is loaded");

		_window.NavigateCurrentTab(Server.OtherUrl("/other"));
		WaitUntil(() => _window.ActiveTab.BlockedUrl != null, "the page is blocked");
		Assert.Null(_window.ActiveTab.VisibleFavicon);

		_window.ResolveBlockedPage(_window.ActiveTab, BrowserWindow.BlockedPageChoice.Cancel);
		Assert.NotNull(_window.ActiveTab.VisibleFavicon);
	}

	[RendererFact]
	public void TheStartPageIsAlwaysAllowed()
	{
		Server.Page("/start", "<title>start</title>");
		Config.BrowserStartPage = Server.Url("/start");
		Restrict();

		WaitUntil(() => _window.Tabs.Count == 1 && _window.ActiveTab.Name == "start", "the start page is open");
	}

	[RendererFact]
	public void OverlaysAreNotRestricted()
	{
		Restrict();
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Overlay", Url = Server.Url("/overlay"), BaseVisibility = BaseVisibility.Hidden });
		Overlays.SetOverlaySize(Overlays.ActiveConfigs.Values.Single(c => c.Name == "Overlay").Guid, new Vector2(300, 300));

		WaitUntil(() => Server.Hits("/overlay") == 1, "the overlay is open");
	}

	private void Restrict(params string[] sites)
	{
		Config.OnlyAllowedSites = true;
		Config.AllowedSites.AddRange(sites);
		Overlays.SyncNow();
	}

	private void Block(string path)
	{
		Restrict("example.com");
		Run(0.1);
		_window.NavigateCurrentTab(Server.Url(path));
		WaitUntil(() => _window.ActiveTab.BlockedUrl != null, $"{path} is blocked");
	}

	#endregion

	#region Painting

	[RendererFact]
	public void BackgroundTabsArePausedButKeepRunning()
	{
		Server.Page("/animated", _animatedPage);
		Open("/animated", "1");
		WaitUntil(() => Server.Hits("/frame") > 0, "the page is animated");
		_window.AddTab();
		Run(0.6);

		int frames = Server.Hits("/frame");
		int timer = Server.Hits("/timer");
		WaitUntil(() => Server.Hits("/timer") > timer + 1, "the page is still running");

		Assert.InRange(Server.Hits("/frame"), frames, frames + 1);
	}

	[RendererFact]
	public void ClosedBrowserIsPausedAndMuted()
	{
		Server.Page("/animated", _animatedPage);
		Open("/animated", "1");
		Assert.False(Overlays.ActiveConfigs[_window.ActiveTab.OverlayGuid].Muted);

		_window.OnClose();
		_isDrawn = false;
		Run(0.6);
		int frames = Server.Hits("/frame");
		Run(0.5);
		Assert.True(Overlays.ActiveConfigs[_window.ActiveTab.OverlayGuid].Muted);
		Assert.InRange(Server.Hits("/frame"), frames, frames + 1);

		_isDrawn = true;
		WaitUntil(() => Server.Hits("/frame") > frames + 2, "the page is animated again");
		Assert.False(Overlays.ActiveConfigs[_window.ActiveTab.OverlayGuid].Muted);
	}

	[RendererFact]
	public void ResizingNeverShowsBlankTextures()
	{
		Server.Page("/white", "<title>white</title><body style='background: white'>");
		Open("/white", "white");
		WaitUntil(() => ReadPixel(_window.ActiveTab.Texture!) == 0xFFFFFFFF, "the page is painted");
		Guid guid = _window.ActiveTab.OverlayGuid;

		int announced = 0;
		ConcurrentQueue<string> blank = new();
		void OnFrame(UpdateFrameMessage msg)
		{
			if (new Guid(msg.Guid.Span) != guid) return;

			announced++;

			// Frame data in shared memory can only be taken by the window, it is checked below
			if (msg.Transport == FrameTransport.SharedMemory) return;

			// Look at it right away, blank textures get painted moments later
			using ImGuiTexture texture = Fixture.RenderProcess.Textures.Create(msg);
			uint pixel = ReadPixel(texture);
			if (pixel != 0xFFFFFFFF) blank.Enqueue($"{pixel:X8}");
		}

		Fixture.Rpc.UpdateFrame += OnFrame;
		for (int i = 0; i < 60; i++)
		{
			_windowSize -= new Vector2(4, 2);
			Run(0.015);
			uint shown = ReadPixel(_window.ActiveTab.Texture!);
			if (shown != 0xFFFFFFFF) blank.Enqueue($"shown: {shown:X8}");
		}

		WaitUntil(() => _window.ActiveTab.Texture!.Size.X < _windowSize.X, "the texture has the final size");
		Fixture.Rpc.UpdateFrame -= OnFrame;

		Assert.True(announced > 0);
		Assert.Empty(blank);
	}

	[RendererFact]
	public void RecoversFromARendererCrash()
	{
		Server.Page("/page", "<title>page</title>");
		Open("/page", "page");
		ImGuiTexture? oldTexture = _window.ActiveTab.Texture;

		Fixture.RenderProcess.Process.Kill(true);

		WaitUntil(() => _window.ActiveTab.Texture != oldTexture && Server.Hits("/page") == 2, "the page is back", 25);
	}

	/// <summary>
	/// Chromium only accepts the ports of local programs at the start.
	/// </summary>
	[RendererFact]
	public void NewLocalProgramsRestartTheRenderer()
	{
		Server.Page("/page", "<title>page</title>");
		Open("/page", "page");
		int process = Fixture.RenderProcess.Process.Id;
		string[] endpoints = [$"127.0.0.1:{TestServer.FindFreePort()}"];

		Fixture.RenderProcess.AddLocalEndpoints(endpoints);
		WaitUntil(() => Server.Hits("/page") == 2, "the page is back", 25);
		int newProcess = Fixture.RenderProcess.Process.Id;
		Assert.NotEqual(process, newProcess);

		Fixture.RenderProcess.AddLocalEndpoints(endpoints);
		Run(2.5);
		Assert.Equal(newProcess, Fixture.RenderProcess.Process.Id);
	}

	#endregion

	#region Input

	[RendererFact]
	public void DraggingInThePageStaysInThePage()
	{
		Server.Page("/mouse", "<title>mouse</title><body style='background: white'>text<script>for (const e of ['mousedown', 'mouseup']) addEventListener(e, () => fetch('/' + e))</script>");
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

		WaitUntil(() => Server.Hits("/mouseup") == 1, "the page gets the mouse-up from outside of the window");
		Run(0.05);
		Assert.Equal(1, Server.Hits("/mousedown"));
		Assert.Equal(windowPos, _windowPos);
		Assert.False(_window.IsMouseInContent);
	}

	[RendererFact]
	public void TextCanBeSelectedByDragging()
	{
		Server.Page("/text",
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

		WaitUntil(() => Server.Hits("/selected") == 1, "text is selected");
	}

	[RendererFact]
	public void FastTypingKeepsTheOrder()
	{
		Server.Page("/type",
			"""
			<title>unfocused:</title><body style="background: white"><input id="i" style="width: 100%; height: 300px"><script>
				setInterval(() => document.title = (document.activeElement == i ? 'focused:' : 'unfocused:') + i.value, 50);
			</script>
			""");
		Open("/type", "unfocused:");
		MoveMouse(100, 100);
		for (int i = 0; i < 20 && _window.ActiveTab.Name != "focused:"; i++)
		{
			// Chromium ignores clicks right after loading a page
			Click();
			Run(0.2);
		}

		string text = string.Concat(Enumerable.Range(100, 200));
		foreach (char c in text)
		{
			_window.WndProcMessage(WindowsMessage.WM_CHAR, c, 1);
		}

		Run(0.5);
		for (int i = 0; i < 50 && _window.ActiveTab.Name.Length < text.Length; i++) Run(0.1);
		Assert.Equal("focused:" + text, _window.ActiveTab.Name);
	}

	[RendererFact]
	public void ControlClickOnReloadSkipsTheCache()
	{
		Server.Page("/reload", "<title>reload</title>");
		Open("/reload", "reload");
		Assert.Equal(1, Server.Hits("/reload"));

		// Third button of the row above the page
		HoldKeys(VK.VK_CONTROL);
		MoveMouse(53, -15);
		Click();
		HoldKeys();

		WaitUntil(() => Server.Hits("/reload") == 2, "the page is reloaded");
		Assert.Equal("no-cache", Server.LastHeader("/reload", "Cache-Control"));
	}

	[RendererFact]
	public void KeyboardIsOnlyCapturedWhileTheWindowIsDrawn()
	{
		Server.Page("/keys", "<title>keys</title><body style='background: white'>text<script>addEventListener('keydown', () => fetch('/keydown'))</script>");
		Open("/keys", "keys");
		Run(0.3);

		Assert.False(PressKey());
		MoveMouse(200, 200);
		Click();
		Assert.True(PressKey());
		WaitUntil(() => Server.Hits("/keydown") == 1, "the page gets the key");

		_isDrawn = false;
		Run(0.1);
		Assert.False(PressKey());
	}

	#endregion

	private void Open(string path, string? title = null)
	{
		Run(0.05);
		_window.NavigateCurrentTab(Server.Url(path));
		WaitUntil(() => (title != null ? _window.ActiveTab.Name == title : _window.ActiveTab.LoadedUrl == Server.Url(path)) && _window.ActiveTab.Texture != null, $"{path} is open");
	}

	private BrowserTab OpenInNewTab(string path, string title)
	{
		_window.OpenTab(Server.Url(path), "");
		WaitUntil(() => _window.ActiveTab.Name == title && _window.ActiveTab.Texture != null, $"{path} is open");
		return _window.ActiveTab;
	}

	private uint ReadPixel(ImGuiTexture texture) => Fixture.Graphics.ReadPixel(texture, 300, 300);

	private bool PressKey() => _window.WndProcMessage(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled;

	protected override void Draw()
	{
		if (!_isDrawn) return;

		ImGui.SetNextWindowPos(new Vector2(100, 100), ImGuiCond.FirstUseEver);
		ImGui.SetNextWindowSize(_windowSize);
		ImGui.Begin("Browser test");
		_window.Draw();
		_windowPos = ImGui.GetWindowPos();
		ImGui.End();
	}
}