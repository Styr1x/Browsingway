using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using Browsingway.Interop;
using Browsingway.Services.PluginIpc;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// Pages of other plugins, without the IPC layer.
/// </summary>
public sealed class PluginWebContentTests : UiTest
{
	private const string _white = "<body style='margin: 0; background: white'>text";

	private readonly PluginWebContentManager _webContents;
	private readonly List<JsonObject> _events = [];
	private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("BrowsingwayTests");
	private PluginWebContent? _drawnContent;
	private Vector2 _pagePos;
	private Vector2 _windowPos;
	private Vector2 _size = new(400, 300);
	private WebContentDrawResult _result;
	private float _scroll;

	public PluginWebContentTests(RendererFixture fixture) : base(fixture)
	{
		_webContents = new PluginWebContentManager(Dalamud.Services, fixture.RenderProcess, Overlays, WindowSystem, DevPaths.PluginDir, _ => true);
	}

	protected override Vector2 ContentPos => _pagePos;

	protected override void DisposeWindow()
	{
		_webContents.Dispose();
		_directory.Delete(true);
	}

	#region Content

	[RendererFact]
	public void HtmlIsShown()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = "<title>Hello</title><body style='margin: 0; background: rgb(255, 0, 0)'>" });

		WaitUntilPainted(webContent, 0xFFFF0000);
		Assert.Equal(PluginContentConstants.Address, Event("loaded")["url"]!.ToString());
		Assert.Equal(200, (int)Event("loaded")["status"]!);
		Assert.Equal("Hello", Event("title")["title"]!.ToString());
	}

	[RendererFact]
	public void HtmlCanBeReplaced()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = "<body style='background: rgb(255, 0, 0)'>" });
		WaitUntilPainted(webContent, 0xFFFF0000);

		webContent.Update(webContent.Options with { Html = "<body style='background: rgb(0, 255, 0)'>" });

		WaitUntilPainted(webContent, 0xFF00FF00);
	}

	[RendererFact]
	public void FoldersServeTheirFiles()
	{
		string folder = _directory.CreateSubdirectory("web").FullName;
		File.WriteAllText(Path.Combine(folder, "index.html"), "<link rel='stylesheet' href='sub/my style.css'><script src='/app.js'></script><body>");
		Directory.CreateDirectory(Path.Combine(folder, "sub"));
		File.WriteAllText(Path.Combine(folder, "sub", "my style.css"), "body { background: rgb(0, 0, 255) }");
		File.WriteAllText(Path.Combine(folder, "app.js"), "browsingway.postMessage('script works')");

		PluginWebContent webContent = Show(new PluginWebContentOptions { Folder = folder });

		WaitUntilPainted(webContent, 0xFF0000FF);
		Assert.Equal("script works", Event("message")["message"]!.ToString());
	}

	/// <summary>
	/// Scripts and frames don't need permission of the other site, unlike fetch.
	/// </summary>
	[RendererFact]
	public void WebsitesCantReadTheFilesOfThePlugin()
	{
		string folder = _directory.CreateSubdirectory("web").FullName;
		File.WriteAllText(Path.Combine(folder, "secret.js"), "window.secret = true");
		File.WriteAllText(Path.Combine(folder, "frame.html"), $"<script>fetch('{Server.Url("/framed")}', {{ mode: 'no-cors' }})</script>");
		File.WriteAllText(Path.Combine(folder, "index.html"), $"<iframe src='{Server.Url("/website")}'></iframe>");
		Server.Page("/website", """
			<script src="https://plugin.browsingway/secret.js"></script><iframe src="https://plugin.browsingway/frame.html"></iframe>
			<script>fetch('/secret-' + window.secret); onload = () => setTimeout(() => fetch('/loaded'), 300)</script>
			""");

		// Embedded by the plugin, and opened directly
		PluginWebContent webContent = Show(new PluginWebContentOptions { Folder = folder });
		WaitUntil(() => Server.Hits("/loaded") == 1, "the embedded website is loaded");
		webContent.ExecuteJs($"location = '{Server.Url("/website")}'");
		WaitUntil(() => Server.Hits("/loaded") == 2, "the website is open");

		Assert.Equal((2, 0, 0), (Server.Hits("/secret-undefined"), Server.Hits("/secret-true"), Server.Hits("/framed")));
	}

	[RendererFact]
	public void FoldersDontGiveAccessToAnythingElse()
	{
		string folder = _directory.CreateSubdirectory("web").FullName;
		File.WriteAllText(Path.Combine(_directory.FullName, "secret.txt"), "secret");
		File.WriteAllText(Path.Combine(_directory.CreateSubdirectory("web-secret").FullName, "secret.txt"), "secret");
		File.WriteAllText(Path.Combine(folder, "index.html"),
			$$"""
			<script>
			const paths = ['../secret.txt', '..%2fsecret.txt', '..%5csecret.txt', '%2e%2e%2fweb-secret%2fsecret.txt', '..%5cweb-secret%5csecret.txt',
				'{{Uri.EscapeDataString(Path.Combine(_directory.FullName, "secret.txt"))}}', 'missing.txt'];
			Promise.all(paths.map(p => fetch('/' + p).then(r => r.status))).then(r => browsingway.postMessage(r));
			</script>
			""");

		Show(new PluginWebContentOptions { Folder = folder });

		Assert.Equal("[404,404,404,404,404,404,404]", Event("message")["message"]!.ToJsonString());
	}

	[RendererFact]
	public void PagesCantOpenLocalFiles()
	{
		string file = Path.Combine(_directory.FullName, "secret.html");
		File.WriteAllText(file, "secret");

		Show(new PluginWebContentOptions { Url = new Uri(file).AbsoluteUri });
		Run(1);

		Assert.DoesNotContain(_events, e => e["event"]!.ToString() == "loaded" && e["url"]!.ToString().StartsWith("file"));
	}

	[RendererFact]
	public void BackgroundIsTransparentUnlessTurnedOff()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = "<body>" });
		WaitUntilPainted(webContent, 0x00000000);

		webContent.Update(webContent.Options with { Transparent = false });

		WaitUntilPainted(webContent, 0xFFFFFFFF);
	}

	[RendererFact]
	public void CssWithSpecialCharactersIsApplied()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions
		{
			Html = "<body style='margin: 0'><div id='a'></div>",
			Css = "#a::before { content: '` ${1} \\\\ </style>'; } body { background: rgb(255, 0, 255); }"
		});

		WaitUntilPainted(webContent, 0xFFFF00FF);
	}

	#endregion

	#region Messages and events

	[RendererFact]
	public void MessagesWorkInBothDirections()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = "<script>addEventListener('browsingway', e => browsingway.postMessage({ answer: e.detail, list: [1, 2.5, null, true] }))</script>" });
		Event("loaded");

		webContent.PostMessage(JsonNode.Parse("""{ "text": "\"quotes\" </script> \u2028 \ud83d\ude00", "nested": { "a": [] } }"""));

		JsonNode message = Event("message")["message"]!;
		Assert.Equal("\"quotes\" </script> \u2028 \ud83d\ude00", message["answer"]!["text"]!.ToString());
		Assert.Equal("[]", message["answer"]!["nested"]!["a"]!.ToJsonString());
		Assert.Equal("[1,2.5,null,true]", message["list"]!.ToJsonString());
		Assert.Equal(PluginContentConstants.Address, Event("message")["url"]!.ToString());
	}

	[RendererFact]
	public void MessagesKeepTheirOrder()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = "<script>addEventListener('browsingway', e => browsingway.postMessage(e.detail))</script>" });
		Event("loaded");

		for (int i = 0; i < 500; i++) webContent.PostMessage(i);

		WaitUntil(() => Messages().Count == 500, "all messages are back");
		Assert.Equal(Enumerable.Range(0, 500).Select(i => $"{i}"), Messages());
	}

	[RendererFact]
	public void OnlyThePageItselfCanSendMessages()
	{
		Server.Page("/frame", "<script>try { browsingway.postMessage('from frame') } catch {} fetch('/frame-done')</script>");
		Server.Page("/main", "<iframe src='/frame'></iframe>");

		PluginWebContent webContent = Show(new PluginWebContentOptions { Url = Server.Url("/main") });
		WaitUntil(() => Server.Hits("/frame-done") > 0, "the frame has sent its message");
		webContent.ExecuteJs("browsingway.postMessage('from page')");

		Assert.Equal("from page", Event("message")["message"]!.ToString());
		Assert.Single(_events, e => e["event"]!.ToString() == "message");
	}

	[RendererFact]
	public void NavigationIsReported()
	{
		Server.Page("/links", "<title>links</title><a href='/target' target='_blank' style='display: block; height: 300px'>link</a>");
		PluginWebContent webContent = Show(new PluginWebContentOptions { Url = Server.Url("/links") });
		Event("loaded");
		Run(0.5);

		MoveMouse(50, 50);
		Click();
		Assert.Equal(Server.Url("/target"), Event("openWindow")["url"]!.ToString());
		Assert.Equal(0, Server.Hits("/target"));

		webContent.Update(webContent.Options with { Url = "http://does-not-exist.invalid/" });
		Assert.Contains("ERR_", Event("loadFailed")["reason"]!.ToString());
	}

	[RendererFact]
	public void RestartedRendererGetsThePageBack()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = "<body style='background: rgb(255, 0, 0)'><script>browsingway.postMessage('started')</script>" });
		WaitUntilPainted(webContent, 0xFFFF0000);
		Event("message");
		_events.Clear();

		Fixture.RenderProcess.Process.Kill(true);

		Event("restarted", 20);
		Assert.Equal("started", Event("message", 20)["message"]!.ToString());
		WaitUntilPainted(webContent, 0xFFFF0000);
	}

	#endregion

	#region Separation

	[RendererFact]
	public void PluginsDontShareStorage()
	{
		const string Html = "<script>const old = localStorage.getItem('a') + document.cookie; localStorage.setItem('a', 'x'); document.cookie = 'b=y'; fetch('/done'); browsingway.postMessage(old)</script>";
		Server.Page("/storage", Html);
		string first = $"First{Guid.NewGuid():N}";

		string Open(string owner)
		{
			_events.Clear();
			PluginWebContent webContent = Show(new PluginWebContentOptions { Url = Server.Url("/storage") }, owner);
			string result = Event("message")["message"]!.ToString();
			Run(0.2);
			_webContents.Remove(webContent);
			Run(0.4);
			return result;
		}

		Assert.Equal("null", Open(first));
		Assert.Equal("xb=y", Open(first));
		Assert.Equal("null", Open($"Second{Guid.NewGuid():N}"));
	}

	[RendererFact]
	public void AllPagesOfAPluginCanBeRemoved()
	{
		Show(new PluginWebContentOptions { Html = _white }, "A");
		PluginWebContent other = Show(new PluginWebContentOptions { Html = _white }, "B");
		Show(new PluginWebContentOptions { Html = _white }, "A");
		_drawnContent = null;

		_webContents.RemoveAll("A");

		Assert.Same(other, Assert.Single(_webContents.All));
	}

	#endregion

	#region Drawing and input

	[RendererFact]
	public void DrawnPagesGetInput()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions
		{
			Html =
				"""
				<body style="margin: 0; background: white; height: 3000px">text<script>
				for (const e of ['mousedown', 'mouseup', 'keydown']) addEventListener(e, x => browsingway.postMessage(e + (x.clientX ?? x.key)));
				addEventListener('scroll', () => browsingway.postMessage('scroll'), { once: true });
				</script>
				"""
		});
		WaitUntilPainted(webContent, 0xFFFFFFFF);
		Run(0.5);
		Vector2 windowPos = _windowPos;

		MoveMouse(100, 100);
		Assert.True(_result.IsHovered);
		Click();
		WaitUntil(() => Messages().Any(m => m.StartsWith("mouseup")), "the click has arrived");
		Assert.True(_result.HasFocus);
		Assert.True(_webContents.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
		WaitUntil(() => Messages().Any(m => m.StartsWith("keydown")), "the key has arrived");

		// The wheel scrolls the page, not the window
		ImGui.GetIO().AddMouseWheelEvent(0, -3);
		WaitUntil(() => Messages().Contains("scroll"), "the page was scrolled");
		Assert.Equal(0, _scroll);

		// Dragging doesn't move the window
		ImGui.GetIO().AddMouseButtonEvent(0, true);
		Run(0.05);
		MoveMouse(250, 200);
		ImGui.GetIO().AddMouseButtonEvent(0, false);
		Run(0.1);
		Assert.Equal(windowPos, _windowPos);

		// The game gets the keyboard back when the page is not drawn anymore
		_drawnContent = null;
		Run(0.1);
		Assert.False(_webContents.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
	}

	[RendererFact]
	public void RestingMouseSendsNothing()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions
		{
			Html = "<body style='margin: 0; background: white; height: 300px'>text<script>addEventListener('mousemove', e => browsingway.postMessage(e.clientX))</script>"
		});
		WaitUntilPainted(webContent, 0xFFFFFFFF);
		Run(0.5);
		MoveMouse(100, 100);
		WaitUntil(() => Messages().Count > 0, "the page knows the mouse");
		Run(0.3);
		int count = Messages().Count;

		Run(0.5);

		Assert.Equal(count, Messages().Count);
	}

	[RendererFact]
	public void ThePageHasTheSizeItIsDrawnWith()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions { Html = _white });
		WaitUntilPainted(webContent, 0xFFFFFFFF);

		_size = new Vector2(500, 200);

		WaitUntil(() => webContent.GetTexture()!.Size == _size, "the page has the new size");
	}

	[RendererFact]
	public void PagesCanBeUsedAsTexture()
	{
		PluginWebContent webContent = _webContents.Create("Test", new PluginWebContentOptions
		{
			Width = 320, Height = 240,
			Html = "<body style='margin: 0; background: white'><input id='i' autofocus style='width: 100%; height: 200px' oninput='browsingway.postMessage(i.value)'>"
		});
		webContent.EventRaised += _events.Add;
		WaitUntil(() => webContent.GetTexture() != null, "there is a texture");
		Assert.Equal(new Vector2(320, 240), webContent.GetTexture()!.Size);

		WaitUntil(() => { webContent.GetTexture(); return _events.Any(e => e["event"]!.ToString() == "loaded"); }, "the page is loaded");
		for (int i = 0; i < 20 && Messages().Count == 0; i++)
		{
			webContent.SendMouse(new Vector2(50, 50), down: MouseButton.Primary);
			webContent.SendMouse(new Vector2(50, 50), up: MouseButton.Primary);
			webContent.InsertText("\u00e4 \ud83d\ude00");
			for (int f = 0; f < 20; f++) { webContent.GetTexture(); Run(0.01); }
		}

		Assert.StartsWith("\u00e4 \ud83d\ude00", Messages()[0]);

		// Keyboard on demand
		Assert.False(_webContents.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
		webContent.SetKeyboardFocus(true);
		webContent.GetTexture();
		Assert.True(_webContents.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
	}

	[RendererFact]
	public void PagesAreOnlyPaintedWhileTheyAreUsed()
	{
		Server.Page("/animated", "<body style='background: white'><script>let n = 0; (function f() { if (++n % 5 == 0) fetch('/frame'); requestAnimationFrame(f) })(); setInterval(() => fetch('/timer'), 100)</script>");
		PluginWebContent webContent = Show(new PluginWebContentOptions { Url = Server.Url("/animated") });
		WaitUntil(() => Server.Hits("/frame") > 2, "the page is painted");

		_drawnContent = null;
		Run(1.2);
		int frames = Server.Hits("/frame");
		int timer = Server.Hits("/timer");
		Run(0.6);
		Assert.InRange(Server.Hits("/frame"), frames, frames + 1);

		// Scripts keep running, but Chromium limits timers to about one per second
		WaitUntil(() => Server.Hits("/timer") > timer, "the timer still runs");

		_drawnContent = webContent;
		WaitUntil(() => Server.Hits("/frame") > frames + 2, "the page is painted again");
	}

	[RendererFact]
	public void FramerateCanBeChangedWithoutLosingThePage()
	{
		PluginWebContent webContent = Show(new PluginWebContentOptions
		{
			Html = "<body style='background: white'><script>let n = 0; (function f() { n++; requestAnimationFrame(f) })(); setInterval(() => { browsingway.postMessage(n * 2); n = 0 }, 500)</script>"
		});
		WaitUntil(() => Messages().Count > 0 && int.Parse(Messages()[^1]) > 40, "the page runs with 60 fps");

		webContent.Update(webContent.Options with { Framerate = 10 });

		WaitUntil(() => int.Parse(Messages()[^1]) is > 2 and < 20, "the page runs with 10 fps");
		Assert.Single(_events, e => e["event"]!.ToString() == "loaded");
	}

	#endregion

	private PluginWebContent Show(PluginWebContentOptions options, string owner = "Test")
	{
		PluginWebContent webContent = _webContents.Create(owner, options);
		webContent.EventRaised += _events.Add;
		_drawnContent = webContent;
		return webContent;
	}

	private JsonObject Event(string name, int seconds = 10)
	{
		WaitUntil(() => _events.Any(e => e["event"]!.ToString() == name), $"event {name}", seconds);
		return _events.First(e => e["event"]!.ToString() == name);
	}

	private List<string> Messages() => _events.Where(e => e["event"]!.ToString() == "message").Select(e => e["message"]!.ToString()).ToList();

	private void WaitUntilPainted(PluginWebContent webContent, uint color)
	{
		string last = "nothing";
		try
		{
			WaitUntil(() =>
			{
				ImGuiSharedTexture? texture = webContent.GetTexture();
				if (texture == null) return false;

				uint pixel = Fixture.Graphics.ReadPixel(texture, 200, 200);
				last = $"{pixel:X8}";
				return pixel == color;
			}, "the page is painted");
		}
		catch (Exception e)
		{
			throw new Exception($"Expected {color:X8}, last pixel was {last}", e);
		}
	}

	protected override void Draw()
	{
		ImGui.SetNextWindowPos(new Vector2(100, 100), ImGuiCond.FirstUseEver);
		ImGui.SetNextWindowSize(new Vector2(600, 400));
		ImGui.Begin("Window of another plugin");
		ImGui.Text("Some text above the page");
		if (_drawnContent != null)
		{
			_pagePos = ImGui.GetCursorScreenPos();
			_result = _drawnContent.Draw(_size, 1, true);
		}

		// Makes the window scrollable
		ImGui.Dummy(new Vector2(10, 1000));
		_scroll = ImGui.GetScrollY();
		_windowPos = ImGui.GetWindowPos();
		ImGui.End();
	}
}