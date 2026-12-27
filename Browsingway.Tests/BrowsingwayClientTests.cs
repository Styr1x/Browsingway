using Browsingway.Services;
using BrowsingwayApi;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// The file that plugin authors copy.
/// </summary>
public sealed class BrowsingwayClientTests : IpcTestBase
{
	private const string _echo = "<title>Echo</title><body style='margin: 0; background: white; height: 600px'>text<script>addEventListener('browsingway', e => browsingway.postMessage(e.detail))</script>";

	private readonly BrowsingwayClient _client;

	public BrowsingwayClientTests(RendererFixture fixture) : base(fixture)
	{
		_client = new BrowsingwayClient(Dalamud.CreatePluginInterface(PluginName, "Test Plugin"), Dalamud.Services.Framework, Dalamud.Services.PluginLog);
	}

	protected override void DisposeWindow()
	{
		_client.Dispose();
		base.DisposeWindow();
	}

	[RendererFact]
	public void PagesSurviveARestartOfBrowsingway()
	{
		int loaded = 0;
		PageDrawResult result = default;
		BrowsingwayPage page = _client.CreatePage(new PageOptions { Html = "first", Window = new PageWindowOptions { Locked = true } });
		page.Loaded += (_, _) => loaded++;
		DrawContent = () => result = page.Draw(new Vector2(300, 200));
		Run(0.1);
		Assert.False(_client.IsAvailable);
		Assert.False(result.IsDrawn);
		page.Update(new PageOptions { Html = _echo, Window = new PageWindowOptions { Visible = false } });

		Ipc.Start();
		Run(0.1);
		Assert.True(_client.IsAvailable);
		Assert.True(_client.Supports("page.html"));
		Assert.Equal(BrowsingwayPermission.Undecided, _client.Permission);

		Allow();
		WaitUntil(() => loaded == 1 && result.IsDrawn, "the page is there");
		Assert.Equal(BrowsingwayPermission.Granted, _client.Permission);
		Assert.Equal("Echo", page.Title);

		Ipc.Dispose();
		Pages.RemoveAll(PluginName);
		Run(0.1);
		Assert.False(_client.IsAvailable);
		Assert.False(result.IsDrawn);

		Ipc = CreateService();
		Ipc.Start();
		WaitUntil(() => loaded == 2 && result.IsDrawn, "the page is back");
		Services.Pages.WebPageOptions options = Assert.Single(Pages.Pages).Options;
		Assert.Equal(_echo, options.Html);
		Assert.True(options.Window is { Locked: true, Visible: false });
	}

	[RendererFact]
	public void MovedWindowsComeBackAtTheSamePlace()
	{
		Ipc.Start();
		Allow();
		BrowsingwayPage page = _client.CreatePage(new PageOptions { Html = "", Window = new PageWindowOptions { X = 700, Y = 650, Width = 400, Height = 300 } });
		page.Update(new PageOptions { Window = new PageWindowOptions { Placement = PageWindowPlacement.Anchored, Width = 30 } });
		Run(0.1);
		Services.Pages.WebPageOptions options = Assert.Single(Pages.Pages).Options;
		Assert.True(options.Window is { Placement: Services.Pages.WindowPlacement.Anchored, X: null, Width: 30, Height: null });

		Ipc.Dispose();
		Pages.RemoveAll(PluginName);
		Run(0.1);
		Ipc = CreateService();
		Ipc.Start();

		Assert.Equal(options.Window, Assert.Single(Pages.Pages).Options.Window);
	}

	[RendererFact]
	public void MessagesAreTyped()
	{
		Ipc.Start();
		Allow();
		JsonNode? message = null;
		BrowsingwayPage page = _client.CreatePage(new PageOptions { Html = _echo });
		page.MessageReceived += (m, _) => message = m;
		page.Loaded += (_, _) => page.PostMessage(new { HitPoints = 5, Name = "\u00e4" });

		WaitUntil(() => message != null, "the message is back");

		Assert.Equal(5, (int)message!["hitPoints"]!);
		Assert.Equal("\u00e4", (string)message["name"]!);
	}

	[RendererFact]
	public void NavigatingGoesBackToTheSameAddress()
	{
		Ipc.Start();
		Allow();
		Server.Page("/a", "a").Page("/b", "b");
		List<string> addresses = [];
		BrowsingwayPage page = _client.CreatePage(new PageOptions { Url = Server.Url("/a") });
		page.Loaded += (url, _) => addresses.Add(url);
		WaitUntil(() => addresses.Count == 1, "the first page is open");
		page.ExecuteJs("location.href = '/b'");
		WaitUntil(() => addresses.Count == 2, "the link is open");

		page.Navigate(Server.Url("/a"));
		WaitUntil(() => addresses.Count == 3, "the first page is open again");

		// No second navigation with the next sync
		page.Update(new PageOptions { Muted = true });
		Run(0.8);
		Assert.Equal([Server.Url("/a"), Server.Url("/b"), Server.Url("/a")], addresses);
	}

	[RendererFact]
	public void PagesCanBeUsedAsTexture()
	{
		Ipc.Start();
		Allow();
		List<string> messages = [];
		BrowsingwayPage page = _client.CreatePage(new PageOptions
		{
			Width = 300, Height = 200,
			Html = """
				<body style="margin: 0; background: white; height: 2000px">text<script>
				for (const e of ['mousedown', 'dblclick', 'mouseup', 'contextmenu']) addEventListener(e, x => browsingway.postMessage(e + x.button));
				addEventListener('scroll', () => browsingway.postMessage('scroll'), { once: true });
				</script>
				"""
		});
		page.MessageReceived += (m, _) => messages.Add(m!.ToString());
		PageTexture? texture = null;
		DrawContent = () => texture = page.GetTexture();
		WaitUntil(() => texture != null, "there is a picture");
		Assert.Equal(new Vector2(300, 200), texture!.Value.Size);
		Run(0.5);

		Vector2 position = new(50, 50);
		page.MouseMove(position);
		page.MouseDown(position);
		page.MouseUp(position);
		page.MouseDown(position, isDoubleClick: true);
		page.MouseUp(position);
		page.MouseDown(position, PageMouseButton.Right);
		page.MouseUp(position, PageMouseButton.Right);
		// Touchpads send parts of a step
		page.MouseWheel(position, new Vector2(0, -0.5f));

		WaitUntil(() => messages.Contains("scroll"), "the page was scrolled");
		Assert.Equal(["mousedown0", "mouseup0", "mousedown0", "mouseup0", "dblclick0", "mousedown2"], messages.Take(6));
	}

	[RendererFact]
	public void ErrorsAreLoggedOnce()
	{
		List<string> log = [];
		Dalamud.LogWritten += log.Add;
		Ipc.Start();
		Allow();

		for (int i = 0; i < 3; i++) _client.CreatePage(new PageOptions { Url = "nonsense" });
		Run(0.1);

		Assert.Contains("invalid_value", Assert.Single(log, l => l.Contains("Page.Create")));
	}

	[RendererFact]
	public void DeniedPagesComeBackWhenTheUserChangesTheirMind()
	{
		Ipc.Start();
		BrowsingwayPage page = _client.CreatePage(new PageOptions { Html = _echo });
		Run(0.1);

		Permissions.Set(new CallingPlugin(PluginName, "Test Plugin"), false);
		Assert.Equal(BrowsingwayPermission.Denied, _client.Permission);
		Assert.Empty(Pages.Pages);

		Allow();
		Assert.Single(Pages.Pages);

		page.Dispose();
		Run(0.1);
		Assert.Empty(Pages.Pages);
	}

	[RendererFact]
	public void OverlaysCanBeSuggested()
	{
		Ipc.Start();
		_client.SuggestOverlay(new OverlaySuggestion
		{
			Name = "Timers", Url = "https://example.com", Visibility = OverlayVisibility.Hidden,
			Window = new PageWindowOptions { Placement = PageWindowPlacement.Anchored, Anchor = PageWindowAnchor.BottomRight },
			VisibilityRules = [.. Enum.GetValues<OverlayTrigger>().Select(t => new OverlayVisibilityRule { Trigger = t, Action = OverlayAction.Disable })]
		});
		Run(0.1);

		OverlayConfiguration overlay = Assert.Single(Suggestions).Overlay;
		Assert.Equal((ScreenPositionMode.BottomRight, BaseVisibility.Hidden), (overlay.PositionMode, overlay.BaseVisibility));
		Assert.Equal(Enum.GetNames<VisibilityTrigger>().Order(), overlay.VisibilityRules.Select(r => r.Trigger.ToString()).Order());
		Assert.All(overlay.VisibilityRules, r => Assert.Equal(VisibilityAction.Disable, r.Action));
	}
}