using Browsingway.Services;
using BrowsingwayApi;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// The file that plugin authors copy.
/// </summary>
public sealed class BrowsingwayClientTests : PluginIpcTestBase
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
		WebContentDrawResult result = default;
		WebContent webContent = _client.CreateWebContent(new WebContentOptions { Html = "first", Window = new WebContentWindowOptions { Locked = true } });
		webContent.Loaded += (_, _) => loaded++;
		DrawContent = () => result = webContent.Draw(new Vector2(300, 200));
		Run(0.1);
		Assert.False(_client.IsAvailable);
		Assert.False(result.IsDrawn);
		webContent.Update(new WebContentOptions { Html = _echo, Window = new WebContentWindowOptions { Visible = false } });

		Ipc.Start();
		Run(0.1);
		Assert.True(_client.IsAvailable);
		Assert.True(_client.Supports("webContent.html"));
		Assert.Equal(BrowsingwayPermission.Undecided, _client.Permission);

		Allow();
		WaitUntil(() => loaded == 1 && result.IsDrawn, "the page is there");
		Assert.Equal(BrowsingwayPermission.Granted, _client.Permission);
		Assert.Equal("Echo", webContent.Title);

		Ipc.Dispose();
		WebContents.RemoveAll(PluginName);
		Run(0.1);
		Assert.False(_client.IsAvailable);
		Assert.False(result.IsDrawn);

		Ipc = CreateService();
		Ipc.Start();
		WaitUntil(() => loaded == 2 && result.IsDrawn, "the page is back");
		Services.PluginIpc.PluginWebContentOptions options = Assert.Single(WebContents.All).Options;
		Assert.Equal(_echo, options.Html);
		Assert.True(options.Window is { Locked: true, Visible: false });
	}

	[RendererFact]
	public void MovedWindowsComeBackAtTheSamePlace()
	{
		Ipc.Start();
		Allow();
		WebContent webContent = _client.CreateWebContent(new WebContentOptions { Html = "", Window = new WebContentWindowOptions { X = 700, Y = 650, Width = 400, Height = 300 } });
		webContent.Update(new WebContentOptions { Window = new WebContentWindowOptions { Placement = WebContentWindowPlacement.Anchored, Width = 30 } });
		Run(0.1);
		Services.PluginIpc.PluginWebContentOptions options = Assert.Single(WebContents.All).Options;
		Assert.True(options.Window is { Placement: Services.PluginIpc.WindowPlacement.Anchored, X: null, Width: 30, Height: null });

		Ipc.Dispose();
		WebContents.RemoveAll(PluginName);
		Run(0.1);
		Ipc = CreateService();
		Ipc.Start();

		Assert.Equal(options.Window, Assert.Single(WebContents.All).Options.Window);
	}

	[RendererFact]
	public void MessagesAreTyped()
	{
		Ipc.Start();
		Allow();
		JsonNode? message = null;
		WebContent webContent = _client.CreateWebContent(new WebContentOptions { Html = _echo });
		webContent.MessageReceived += (m, _) => message = m;
		webContent.Loaded += (_, _) => webContent.PostMessage(new { HitPoints = 5, Name = "\u00e4" });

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
		WebContent webContent = _client.CreateWebContent(new WebContentOptions { Url = Server.Url("/a") });
		webContent.Loaded += (url, _) => addresses.Add(url);
		WaitUntil(() => addresses.Count == 1, "the first page is open");
		webContent.ExecuteJs("location.href = '/b'");
		WaitUntil(() => addresses.Count == 2, "the link is open");

		webContent.Navigate(Server.Url("/a"));
		WaitUntil(() => addresses.Count == 3, "the first page is open again");

		// No second navigation with the next sync
		webContent.Update(new WebContentOptions { Muted = true });
		Run(0.8);
		Assert.Equal([Server.Url("/a"), Server.Url("/b"), Server.Url("/a")], addresses);
	}

	[RendererFact]
	public void PagesCanBeUsedAsTexture()
	{
		Ipc.Start();
		Allow();
		List<string> messages = [];
		WebContent webContent = _client.CreateWebContent(new WebContentOptions
		{
			Width = 300, Height = 200,
			Html = """
				<body style="margin: 0; background: white; height: 2000px">text<script>
				for (const e of ['mousedown', 'dblclick', 'mouseup', 'contextmenu']) addEventListener(e, x => browsingway.postMessage(e + x.button));
				addEventListener('scroll', () => browsingway.postMessage('scroll'), { once: true });
				</script>
				"""
		});
		webContent.MessageReceived += (m, _) => messages.Add(m!.ToString());
		WebContentTexture? texture = null;
		DrawContent = () => texture = webContent.GetTexture();
		WaitUntil(() => texture != null, "there is a picture");
		Assert.Equal(new Vector2(300, 200), texture!.Value.Size);
		Run(0.5);

		Vector2 position = new(50, 50);
		webContent.MouseMove(position);
		webContent.MouseDown(position);
		webContent.MouseUp(position);
		webContent.MouseDown(position, isDoubleClick: true);
		webContent.MouseUp(position);
		webContent.MouseDown(position, WebContentMouseButton.Right);
		webContent.MouseUp(position, WebContentMouseButton.Right);
		// Touchpads send parts of a step
		webContent.MouseWheel(position, new Vector2(0, -0.5f));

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

		for (int i = 0; i < 3; i++) _client.CreateWebContent(new WebContentOptions { Url = "nonsense" });
		Run(0.1);

		Assert.Contains("invalid_value", Assert.Single(log, l => l.Contains("WebContent.Create")));
	}

	[RendererFact]
	public void DeniedPagesComeBackWhenTheUserChangesTheirMind()
	{
		Ipc.Start();
		WebContent webContent = _client.CreateWebContent(new WebContentOptions { Html = _echo });
		Run(0.1);

		Permissions.Set(new Services.PluginIpc.CallingPlugin(PluginName, "Test Plugin"), false);
		Assert.Equal(BrowsingwayPermission.Denied, _client.Permission);
		Assert.Empty(WebContents.All);

		Allow();
		Assert.Single(WebContents.All);

		webContent.Dispose();
		Run(0.1);
		Assert.Empty(WebContents.All);
	}

	/// <summary>
	/// E.g. with embedded pictures.
	/// </summary>
	[RendererFact]
	public void LargePagesWork()
	{
		Ipc.Start();
		Allow();
		string? message = null;
		string html = $"<script>onload = () => browsingway.postMessage(document.getElementById('data').textContent.length)</script><pre id='data'>{new string('x', 9_900_000)}</pre>";

		WebContent webContent = _client.CreateWebContent(new WebContentOptions { Html = html, Width = 300, Height = 200 });
		webContent.MessageReceived += (json, _) => message = json?.ToJsonString();
		WaitUntil(() => message != null, "the page is loaded");

		Assert.Equal("9900000", message);
	}

	[RendererFact]
	public void OverlaysCanBeSuggested()
	{
		Ipc.Start();
		_client.SuggestOverlay(new OverlaySuggestion
		{
			Name = "Timers", Url = "https://example.com", Visibility = OverlayVisibility.Hidden,
			Window = new WebContentWindowOptions { Placement = WebContentWindowPlacement.Anchored, Anchor = WebContentWindowAnchor.BottomRight },
			VisibilityRules = [.. Enum.GetValues<OverlayTrigger>().Select(t => new OverlayVisibilityRule { Trigger = t, Action = OverlayAction.Disable })]
		});
		Run(0.1);

		OverlayConfiguration overlay = Assert.Single(Suggestions).Overlay;
		Assert.Equal((ScreenPositionMode.BottomRight, BaseVisibility.Hidden), (overlay.PositionMode, overlay.BaseVisibility));
		Assert.Equal(Enum.GetNames<VisibilityTrigger>().Order(), overlay.VisibilityRules.Select(r => r.Trigger.ToString()).Order());
		Assert.All(overlay.VisibilityRules, r => Assert.Equal(VisibilityAction.Disable, r.Action));
	}
}