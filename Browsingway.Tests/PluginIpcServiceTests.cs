using Browsingway.Dev.Support;
using Browsingway.Interop;
using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

public sealed class PluginIpcServiceTests : PluginIpcTestBase
{
	public PluginIpcServiceTests(RendererFixture fixture) : base(fixture) => Ipc.Start();

	#region Requests and answers

	[RendererFact]
	public async Task OnlyGetInfoWorksInOtherThreads()
	{
		JsonObject info = await Task.Run(() => Call("GetInfo", "{}"), TestContext.Current.CancellationToken);
		JsonObject create = await Task.Run(() => Call("WebContent.Create", """{ "html": "" }"""), TestContext.Current.CancellationToken);

		Assert.Equal("undecided", info["permission"]!.ToString());
		Assert.Equal("wrong_thread", create["error"]!.ToString());
	}

	[RendererTheory]
	[InlineData("WebContent.Create", "", "invalid_json", null)]
	[InlineData("WebContent.Create", "[]", "invalid_json", null)]
	[InlineData("WebContent.Create", """{ "url": "https://a", "url": "https://b" }""", "invalid_json", null)]
	[InlineData("WebContent.Create", "{}", "missing_field", "url")]
	[InlineData("WebContent.Create", """{ "url": "file:///C:/Windows/win.ini" }""", "invalid_value", "url")]
	[InlineData("WebContent.Create", """{ "url": "javascript:alert(1)" }""", "invalid_value", "url")]
	[InlineData("WebContent.Create", """{ "url": 5 }""", "invalid_value", "url")]
	[InlineData("WebContent.Create", """{ "url": "https://a", "html": "" }""", "invalid_value", "html")]
	[InlineData("WebContent.Create", """{ "folder": "relative" }""", "invalid_value", "folder")]
	[InlineData("WebContent.Create", """{ "folder": "C:/does/not/exist" }""", "invalid_value", "folder")]
	[InlineData("WebContent.Create", """{ "html": "", "width": 0 }""", "invalid_value", "width")]
	[InlineData("WebContent.Create", """{ "html": "", "width": 100.5 }""", "invalid_value", "width")]
	[InlineData("WebContent.Create", """{ "html": "", "width": 1e300 }""", "invalid_value", "width")]
	[InlineData("WebContent.Create", """{ "html": "", "muted": "yes" }""", "invalid_value", "muted")]
	[InlineData("WebContent.Create", """{ "html": "", "window": true }""", "invalid_value", "window")]
	[InlineData("WebContent.Create", """{ "html": "", "window": { "anchor": "middle" } }""", "invalid_value", "window.anchor")]
	[InlineData("WebContent.Create", """{ "html": "", "window": { "placement": "anchored", "width": 200 } }""", "invalid_value", "window.width")]
	[InlineData("WebContent.Update", "{}", "missing_field", "webContent")]
	[InlineData("WebContent.Update", """{ "webContent": "nonsense" }""", "unknown_web_content", "webContent")]
	[InlineData("WebContent.Remove", """{ "webContent": "5f0c2d0e000000000000000000000000" }""", "unknown_web_content", "webContent")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "dance" }""", "unknown_action", "action")]
	[InlineData("WebContent.Action", """{ "webContent": "$", "action": "postMessage" }""", "missing_field", "message")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "mouseMove", "x": 1 }""", "missing_field", "y")]
	[InlineData("WebContent.Input", """{ "webContent": "$", "type": "sing" }""", "invalid_value", "type")]
	[InlineData("WebContent.Draw", """{ "webContent": "$", "width": 100, "height": 100 }""", "not_drawing", null)]
	[InlineData("Overlay.Suggest", """{ "name": " ", "url": "https://a" }""", "missing_field", "name")]
	[InlineData("Overlay.Suggest", """{ "name": "a", "url": "https://a", "visibilityRules": [{ "trigger": "inCombat" }] }""", "missing_field", "visibilityRules[0].action")]
	public void WrongRequestsAreExplained(string function, string json, string error, string? field)
	{
		json = json.Replace("$", CreateWebContent("""{ "html": "" }"""));

		JsonObject answer = Call(function, json);

		Assert.False((bool)answer["success"]!);
		Assert.Equal(error, answer["error"]!.ToString());
		Assert.Equal(field, answer["field"]?.ToString());
		Assert.NotEmpty(answer["message"]!.ToString());
		Assert.Single(WebContents.All);
		Assert.Empty(Suggestions);
	}

	[RendererFact]
	public void UnknownFieldsAreReported()
	{
		JsonObject answer = Call("WebContent.Create", """{ "html": "", "rotation": 5, "width": 800.0, "name": null, "window": { "visible": false, "shape": "round" } }""");

		Assert.True((bool)answer["success"]!);
		Assert.Equal("""["rotation","window.shape"]""", answer["ignoredFields"]!.ToJsonString());
	}

	[RendererFact]
	public void PluginsOnlySeeTheirOwnWebContents()
	{
		string webContent = CreateWebContent("""{ "html": "" }""");
		IDalamudPluginInterface other = Dalamud.CreatePluginInterface("Other", "Other");

		foreach (string function in new[] { "WebContent.Update", "WebContent.Action", "WebContent.GetTexture", "WebContent.Input", "WebContent.Remove" })
		{
			Assert.Equal("unknown_web_content", Call(function, $$"""{ "webContent": "{{webContent}}", "action": "reload" }""", other)["error"]!.ToString());
		}

		Assert.Single(WebContents.All);
	}

	[RendererFact]
	public void PagesAreLimitedPerPlugin()
	{
		for (int i = 0; i < 20; i++) CreateWebContent("""{ "html": "" }""");

		Assert.Equal("limit_reached", Call("WebContent.Create", """{ "html": "" }""")["error"]!.ToString());
		Assert.True((bool)Call("WebContent.Create", """{ "html": "" }""", Dalamud.CreatePluginInterface("Other", "Other"))["success"]!);
	}

	#endregion

	#region Permission

	[RendererFact]
	public void PagesStayEmptyUntilTheUserAllowsThem()
	{
		Server.Page("/page", "text");
		List<JsonObject> answers = Listen($"Permission.{PluginName}");
		string webContent = CreateWebContent($$"""{ "url": "{{Server.Url("/page")}}", "window": {} }""");
		List<JsonObject> events = Listen($"WebContent.Event.{webContent}");
		DrawContent = () => Succeed("WebContent.Draw", $$"""{ "webContent": "{{webContent}}", "width": 300, "height": 200 }""");

		Run(0.6);
		Assert.Equal("Test Plugin", Permissions.NextQuestion?.Name);
		Assert.Equal(0, Server.Hits("/page"));
		Assert.Empty(WindowSystem.Windows);
		Assert.False(Overlays.IsSyncPending);

		Allow();
		Assert.Null(Permissions.NextQuestion);
		Assert.Equal("granted", Assert.Single(answers)["permission"]!.ToString());
		Assert.Equal("granted", WaitForEvent(events, "permission")["permission"]!.ToString());
		Assert.Single(WindowSystem.Windows);
		WaitForEvent(events, "loaded");
		Assert.Equal(1, PermissionSaves);
	}

	[RendererFact]
	public void PluginsCanAskAgainAfterTheirAnswerWasRemoved()
	{
		Allow();
		CreateWebContent("""{ "html": "text", "window": {} }""");
		List<JsonObject> answers = Listen($"Permission.{PluginName}");

		Permissions.Remove(PluginName);

		Assert.Equal("denied", Assert.Single(answers)["permission"]!.ToString());
		Assert.Empty(WebContents.All);
		Assert.Empty(WindowSystem.Windows);
		Assert.Equal("undecided", Succeed("GetInfo", "{}")["permission"]!.ToString());

		CreateWebContent("""{ "html": "text" }""");
		Assert.Equal(PluginName, Permissions.NextQuestion?.InternalName);
	}

	[RendererFact]
	public void DeniedPluginsLoseTheirWebContents()
	{
		Allow();
		string webContent = CreateWebContent("""{ "html": "text", "window": {} }""");
		List<JsonObject> events = Listen($"WebContent.Event.{webContent}");
		WaitForEvent(events, "loaded");

		Permissions.Set(new CallingPlugin(PluginName, "Test Plugin"), false);

		Assert.Equal("denied", WaitForEvent(events, "permission")["permission"]!.ToString());
		Assert.Empty(WebContents.All);
		Assert.Empty(WindowSystem.Windows);
		Assert.Equal("permission_denied", Call("WebContent.Create", """{ "html": "" }""")["error"]!.ToString());
		Assert.Equal("permission_denied", Call("Overlay.Suggest", """{ "name": "a", "url": "https://a" }""")["error"]!.ToString());
		Assert.Equal("denied", Succeed("GetInfo", "{}")["permission"]!.ToString());
		Assert.Equal("denied", Succeed("RequestPermission", "{}")["permission"]!.ToString());
		Assert.Null(Permissions.NextQuestion);
		Run(0.2);
	}

	[RendererFact]
	public void ClosedQuestionsOnlyComeBackOnRequest()
	{
		CreateWebContent("""{ "html": "" }""");
		Permissions.Dismiss(Permissions.NextQuestion!);

		CreateWebContent("""{ "html": "" }""");
		Assert.Null(Permissions.NextQuestion);

		Succeed("RequestPermission", "{}");
		Succeed("RequestPermission", "{}");
		Assert.NotNull(Permissions.NextQuestion);
		Permissions.Dismiss(Permissions.NextQuestion);
		Assert.Null(Permissions.NextQuestion);
	}

	[RendererFact]
	public void TheUserIsAskedOneQuestionAfterTheOther()
	{
		using PermissionWindow window = new(Permissions) { IsOpen = false };
		CreateWebContent("""{ "html": "" }""");
		Call("WebContent.Create", """{ "html": "" }""", Dalamud.CreatePluginInterface("Other", "Other"));
		Assert.True(window.IsOpen);

		Vector2 position = default, size = default;
		void DrawWindow()
		{
			if (!window.DrawConditions()) return;
			window.PreDraw();
			ImGui.Begin(window.WindowName, window.Flags);
			window.Draw();
			(position, size) = (ImGui.GetWindowPos(), ImGui.GetWindowSize());
			ImGui.End();
		}

		void ClickButton(float x)
		{
			ImGui.GetIO().AddMousePosEvent(position.X + x, position.Y + size.Y - 18);
			Click();
		}

		DrawContent = DrawWindow;
		Run(0.1);

		// The buttons are in the last row, "Allow" is the first one
		ClickButton(25);
		Assert.Equal((PermissionState.Granted, PermissionState.Undecided), (Permissions.Get(PluginName), Permissions.Get("Other")));
		ClickButton(100);
		Assert.Equal(PermissionState.Denied, Permissions.Get("Other"));
		Assert.False(window.DrawConditions());
	}

	#endregion

	#region Lifetime

	[RendererFact]
	public void PagesOfUnloadedPluginsAreRemoved()
	{
		CreateWebContent("""{ "html": "" }""");
		Call("WebContent.Create", """{ "html": "" }""", Dalamud.CreatePluginInterface("Other", "Other"));

		Dalamud.ReportPluginChange(PluginListInvalidationKind.Unloaded, PluginName);
		Run(0.05);
		Assert.Equal("Other", Assert.Single(WebContents.All).Owner);
		Assert.Equal("Other", Permissions.NextQuestion?.InternalName);

		// Reported after the new version is already loaded
		CreateWebContent("""{ "html": "" }""");
		Dalamud.ReportPluginChange(PluginListInvalidationKind.Loaded, PluginName);
		Dalamud.ReportPluginChange(PluginListInvalidationKind.Update, PluginName);
		Run(0.05);
		Assert.Equal(2, WebContents.All.Count);
	}

	[RendererFact]
	public void OtherPluginsKnowWhenTheApiIsThere()
	{
		List<JsonObject> ready = Listen("Ready");
		List<JsonObject> disposing = Listen("Disposing");

		Ipc.Dispose();
		Assert.Single(disposing);
		Assert.Throws<IpcNotReadyError>(() => Call("GetInfo", "{}"));

		Ipc = CreateService();
		Ipc.Start();
		Assert.Single(ready);
		Succeed("GetInfo", "{}");
	}

	#endregion

	#region WebContents

	[RendererFact]
	public void LargeContentAndMessagesArrive()
	{
		Allow();
		string text = new('\u00e4', 1_000_000);
		string webContent = CreateWebContent(new JsonObject
		{
			["html"] = $"<meta charset='utf-8'><script>addEventListener('browsingway', e => browsingway.postMessage(e.detail))</script><!--{text}-->"
		}.ToJsonString());
		List<JsonObject> events = Listen($"WebContent.Event.{webContent}");
		WaitForEvent(events, "loaded");

		// Escaped it would be larger than the limit
		string message = new('\u00e4', 170_000);
		Succeed("WebContent.Action", new JsonObject { ["webContent"] = webContent, ["action"] = "postMessage", ["message"] = message }.ToJsonString());

		Assert.Equal(message, WaitForEvent(events, "message")["message"]!.ToString());
		JsonObject answer = Call("WebContent.Action", new JsonObject { ["webContent"] = webContent, ["action"] = "postMessage", ["message"] = new string('a', 1_100_000) }.ToJsonString());
		Assert.Equal("message", answer["field"]!.ToString());
	}

	[RendererFact]
	public void WindowsShowThePageAndTakeInput()
	{
		Allow();
		string webContent = CreateWebContent(
			"""
			{
				"html": "<body style='margin: 0; background: white'>text<script>for (const e of ['mousedown', 'keydown']) addEventListener(e, () => browsingway.postMessage(e))</script>",
				"window": { "x": 700, "y": 50, "width": 500, "height": 300, "locked": true }
			}
			""");
		List<JsonObject> events = Listen($"WebContent.Event.{webContent}");
		WaitForEvent(events, "loaded");
		Run(0.5);

		// The cursor of the page is not known until the mouse was inside
		ImGui.GetIO().AddMousePosEvent(800, 150);
		Run(0.3);
		Click();
		WaitUntil(() => events.Exists(e => e["message"]?.ToString() == "mousedown"), "the click has arrived");
		Assert.True(WebContents.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
		WaitUntil(() => events.Exists(e => e["message"]?.ToString() == "keydown"), "the key has arrived");

		JsonObject texture = Succeed("WebContent.GetTexture", $$"""{ "webContent": "{{webContent}}" }""");
		Assert.Equal((500, 300), ((int)texture["width"]!, (int)texture["height"]!));

		// The keyboard belongs to the game as soon as the window is hidden
		Succeed("WebContent.Update", $$"""{ "webContent": "{{webContent}}", "window": { "visible": false } }""");
		Run(0.1);
		Assert.False(WebContents.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);

		Succeed("WebContent.Update", $$"""{ "webContent": "{{webContent}}", "window": null }""");
		Run(0.1);
		Assert.Empty(WindowSystem.Windows);
		Assert.Single(WebContents.All);
	}

	[RendererFact]
	public void WindowsCanBeAddedLaterAndPlaced()
	{
		Allow();
		string webContent = CreateWebContent("""{ "html": "<body style='background: white'>", "name": "Map" }""");
		WaitUntil(() => (long)Succeed("WebContent.GetTexture", $$"""{ "webContent": "{{webContent}}" }""")["texture"]! != 0, "there is a picture");

		Succeed("WebContent.Update", $$"""{ "webContent": "{{webContent}}", "window": { "placement": "anchored", "anchor": "bottomRight", "width": 25, "height": 50 } }""");
		Run(0.1);

		PluginWebContentWindow window = Assert.IsType<PluginWebContentWindow>(Assert.Single(WindowSystem.Windows));
		Vector2 screen = ImGui.GetMainViewport().Size;
		Assert.EndsWith($"###BrowsingwayWebContent-{PluginName}-Map", window.WindowName);
		Assert.Equal(screen * new Vector2(0.75f, 0.5f), window.Position);
		WaitUntil(() => Math.Abs((int)Succeed("WebContent.GetTexture", $$"""{ "webContent": "{{webContent}}" }""")["width"]! - screen.X / 4) < 2, "the page has the size of the window");

		// Two windows can't share an ID
		CreateWebContent("""{ "html": "", "name": "Map", "window": {} }""");
		Assert.Equal(2, WindowSystem.Windows.Select(w => w.WindowName).Distinct().Count());
		Run(0.1);
	}

	[RendererFact]
	public void PagesCanBeRemovedWhileTheyAreDrawn()
	{
		Allow();
		for (int i = 0; i < 5; i++)
		{
			string webContent = CreateWebContent("""{ "html": "<body style='background: white'>", "window": {} }""");
			bool isDrawn = false;
			DrawContent = () => isDrawn = (bool)Succeed("WebContent.Draw", $$"""{ "webContent": "{{webContent}}", "width": 300, "height": 200 }""")["drawn"]!;
			WaitUntil(() => isDrawn, "the page is drawn");

			DrawContent = () =>
			{
				Succeed("WebContent.Draw", $$"""{ "webContent": "{{webContent}}", "width": 300, "height": 200 }""");
				Succeed("WebContent.Remove", $$"""{ "webContent": "{{webContent}}" }""");
				DrawContent = null;
			};
			Run(0.1);
		}

		Assert.Empty(WebContents.All);
		Assert.Empty(WindowSystem.Windows);
	}

	#endregion

	#region Overlays

	[RendererFact]
	public void SuggestionsContainEverything()
	{
		JsonObject answer = Call("Overlay.Suggest",
			"""
			{
				"name": "Timers", "url": "https://example.com", "zoom": 150, "framerate": 30, "muted": true, "css": "a", "js": "b", "visibility": "hidden",
				"window": { "placement": "anchored", "anchor": "left", "x": 5, "y": -5, "width": 20, "height": 30, "opacity": 50, "locked": true, "typeThrough": true },
				"visibilityRules": [{ "trigger": "inCombat", "action": "show", "negated": true, "delay": 5 }, { "trigger": "actAvailable", "action": "disable", "enabled": false }, { "trigger": "inDuty", "action": "show" }, { "trigger": "loggedIn", "action": "enable" }]
			}
			""");

		Assert.Equal("""{"success":true}""", answer.ToJsonString());
		(OverlayConfiguration overlay, string plugin) = Assert.Single(Suggestions);
		Assert.Equal("Test Plugin", plugin);
		Assert.Equal(("Timers", "https://example.com", 150f, 30, true, "a", "b"),
			(overlay.Name, overlay.Url, overlay.Zoom, overlay.Framerate, overlay.Muted, overlay.CustomCss, overlay.CustomJs));
		Assert.Equal((ScreenPositionMode.CenterLeft, 5f, -5f, 20f, 30f), (overlay.PositionMode, overlay.PositionX, overlay.PositionY, overlay.PositionWidth, overlay.PositionHeight));
		Assert.Equal((BaseVisibility.Hidden, 50f, true, true, false), (overlay.BaseVisibility, overlay.Opacity, overlay.Locked, overlay.TypeThrough, overlay.ClickThrough));
		Assert.Equal([(VisibilityTrigger.InCombat, VisibilityAction.Show, true, true, 5), (VisibilityTrigger.ActAvailable, VisibilityAction.Disable, false, false, 0),
				(VisibilityTrigger.InDuty, VisibilityAction.Show, true, false, 0), (VisibilityTrigger.LoggedIn, VisibilityAction.Enable, true, false, 0)],
			overlay.VisibilityRules.Select(r => (r.Trigger, r.Action, r.Enabled, r.Negated, r.DelaySeconds)));
		Assert.Empty(Config.Overlays);

		// Overlays can't store a position in pixels
		answer = Call("Overlay.Suggest", """{ "name": "a", "url": "https://a", "window": { "x": 5, "locked": true } }""");
		Assert.Equal("""["window.x"]""", answer["ignoredFields"]!.ToJsonString());
	}

	#endregion
}