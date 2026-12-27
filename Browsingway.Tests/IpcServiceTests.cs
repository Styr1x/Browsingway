using Browsingway.Dev.Support;
using Browsingway.Interop;
using Browsingway.Services;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

public sealed class IpcServiceTests : IpcTestBase
{
	public IpcServiceTests(RendererFixture fixture) : base(fixture) => Ipc.Start();

	#region Requests and answers

	[RendererFact]
	public async Task OnlyGetInfoWorksInOtherThreads()
	{
		JsonObject info = await Task.Run(() => Call("GetInfo", "{}"), TestContext.Current.CancellationToken);
		JsonObject create = await Task.Run(() => Call("Page.Create", """{ "html": "" }"""), TestContext.Current.CancellationToken);

		Assert.Equal("undecided", info["permission"]!.ToString());
		Assert.Equal("wrong_thread", create["error"]!.ToString());
	}

	[RendererTheory]
	[InlineData("Page.Create", "", "invalid_json", null)]
	[InlineData("Page.Create", "[]", "invalid_json", null)]
	[InlineData("Page.Create", """{ "url": "https://a", "url": "https://b" }""", "invalid_json", null)]
	[InlineData("Page.Create", "{}", "missing_field", "url")]
	[InlineData("Page.Create", """{ "url": "file:///C:/Windows/win.ini" }""", "invalid_value", "url")]
	[InlineData("Page.Create", """{ "url": "javascript:alert(1)" }""", "invalid_value", "url")]
	[InlineData("Page.Create", """{ "url": 5 }""", "invalid_value", "url")]
	[InlineData("Page.Create", """{ "url": "https://a", "html": "" }""", "invalid_value", "html")]
	[InlineData("Page.Create", """{ "folder": "relative" }""", "invalid_value", "folder")]
	[InlineData("Page.Create", """{ "folder": "C:/does/not/exist" }""", "invalid_value", "folder")]
	[InlineData("Page.Create", """{ "html": "", "width": 0 }""", "invalid_value", "width")]
	[InlineData("Page.Create", """{ "html": "", "width": 100.5 }""", "invalid_value", "width")]
	[InlineData("Page.Create", """{ "html": "", "width": 1e300 }""", "invalid_value", "width")]
	[InlineData("Page.Create", """{ "html": "", "muted": "yes" }""", "invalid_value", "muted")]
	[InlineData("Page.Create", """{ "html": "", "window": true }""", "invalid_value", "window")]
	[InlineData("Page.Create", """{ "html": "", "window": { "anchor": "middle" } }""", "invalid_value", "window.anchor")]
	[InlineData("Page.Create", """{ "html": "", "window": { "placement": "anchored", "width": 200 } }""", "invalid_value", "window.width")]
	[InlineData("Page.Update", "{}", "missing_field", "page")]
	[InlineData("Page.Update", """{ "page": "nonsense" }""", "unknown_page", "page")]
	[InlineData("Page.Remove", """{ "page": "5f0c2d0e000000000000000000000000" }""", "unknown_page", "page")]
	[InlineData("Page.Action", """{ "page": "$", "action": "dance" }""", "unknown_action", "action")]
	[InlineData("Page.Action", """{ "page": "$", "action": "postMessage" }""", "missing_field", "message")]
	[InlineData("Page.Input", """{ "page": "$", "type": "mouseMove", "x": 1 }""", "missing_field", "y")]
	[InlineData("Page.Input", """{ "page": "$", "type": "sing" }""", "invalid_value", "type")]
	[InlineData("Page.Draw", """{ "page": "$", "width": 100, "height": 100 }""", "not_drawing", null)]
	[InlineData("Overlay.Suggest", """{ "name": " ", "url": "https://a" }""", "missing_field", "name")]
	[InlineData("Overlay.Suggest", """{ "name": "a", "url": "https://a", "visibilityRules": [{ "trigger": "inCombat" }] }""", "missing_field", "visibilityRules[0].action")]
	public void WrongRequestsAreExplained(string function, string json, string error, string? field)
	{
		json = json.Replace("$", CreatePage("""{ "html": "" }"""));

		JsonObject answer = Call(function, json);

		Assert.False((bool)answer["success"]!);
		Assert.Equal(error, answer["error"]!.ToString());
		Assert.Equal(field, answer["field"]?.ToString());
		Assert.NotEmpty(answer["message"]!.ToString());
		Assert.Single(Pages.Pages);
		Assert.Empty(Suggestions);
	}

	[RendererFact]
	public void UnknownFieldsAreReported()
	{
		JsonObject answer = Call("Page.Create", """{ "html": "", "rotation": 5, "width": 800.0, "name": null, "window": { "visible": false, "shape": "round" } }""");

		Assert.True((bool)answer["success"]!);
		Assert.Equal("""["rotation","window.shape"]""", answer["ignoredFields"]!.ToJsonString());
	}

	[RendererFact]
	public void PluginsOnlySeeTheirOwnPages()
	{
		string page = CreatePage("""{ "html": "" }""");
		IDalamudPluginInterface other = Dalamud.CreatePluginInterface("Other", "Other");

		foreach (string function in new[] { "Page.Update", "Page.Action", "Page.GetTexture", "Page.Input", "Page.Remove" })
		{
			Assert.Equal("unknown_page", Call(function, $$"""{ "page": "{{page}}", "action": "reload" }""", other)["error"]!.ToString());
		}

		Assert.Single(Pages.Pages);
	}

	[RendererFact]
	public void PagesAreLimitedPerPlugin()
	{
		for (int i = 0; i < 20; i++) CreatePage("""{ "html": "" }""");

		Assert.Equal("limit_reached", Call("Page.Create", """{ "html": "" }""")["error"]!.ToString());
		Assert.True((bool)Call("Page.Create", """{ "html": "" }""", Dalamud.CreatePluginInterface("Other", "Other"))["success"]!);
	}

	#endregion

	#region Permission

	[RendererFact]
	public void PagesStayEmptyUntilTheUserAllowsThem()
	{
		Server.Page("/page", "text");
		List<JsonObject> answers = Listen($"Permission.{PluginName}");
		string page = CreatePage($$"""{ "url": "{{Server.Url("/page")}}", "window": {} }""");
		List<JsonObject> events = Listen($"Page.Event.{page}");
		DrawContent = () => Succeed("Page.Draw", $$"""{ "page": "{{page}}", "width": 300, "height": 200 }""");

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
	public void DeniedPluginsLoseTheirPages()
	{
		Allow();
		string page = CreatePage("""{ "html": "text", "window": {} }""");
		List<JsonObject> events = Listen($"Page.Event.{page}");
		WaitForEvent(events, "loaded");

		Permissions.Set(new CallingPlugin(PluginName, "Test Plugin"), false);

		Assert.Equal("denied", WaitForEvent(events, "permission")["permission"]!.ToString());
		Assert.Empty(Pages.Pages);
		Assert.Empty(WindowSystem.Windows);
		Assert.Equal("permission_denied", Call("Page.Create", """{ "html": "" }""")["error"]!.ToString());
		Assert.Equal("permission_denied", Call("Overlay.Suggest", """{ "name": "a", "url": "https://a" }""")["error"]!.ToString());
		Assert.Equal("denied", Succeed("GetInfo", "{}")["permission"]!.ToString());
		Assert.Equal("denied", Succeed("RequestPermission", "{}")["permission"]!.ToString());
		Assert.Null(Permissions.NextQuestion);
		Run(0.2);
	}

	[RendererFact]
	public void ClosedQuestionsOnlyComeBackOnRequest()
	{
		CreatePage("""{ "html": "" }""");
		Permissions.Dismiss(Permissions.NextQuestion!);

		CreatePage("""{ "html": "" }""");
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
		CreatePage("""{ "html": "" }""");
		Call("Page.Create", """{ "html": "" }""", Dalamud.CreatePluginInterface("Other", "Other"));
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
		CreatePage("""{ "html": "" }""");
		Call("Page.Create", """{ "html": "" }""", Dalamud.CreatePluginInterface("Other", "Other"));

		Dalamud.ReportPluginChange(PluginListInvalidationKind.Unloaded, PluginName);
		Run(0.05);
		Assert.Equal("Other", Assert.Single(Pages.Pages).Owner);
		Assert.Equal("Other", Permissions.NextQuestion?.InternalName);

		// Reported after the new version is already loaded
		CreatePage("""{ "html": "" }""");
		Dalamud.ReportPluginChange(PluginListInvalidationKind.Loaded, PluginName);
		Dalamud.ReportPluginChange(PluginListInvalidationKind.Update, PluginName);
		Run(0.05);
		Assert.Equal(2, Pages.Pages.Count);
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

	#region Pages

	[RendererFact]
	public void LargeContentAndMessagesArrive()
	{
		Allow();
		string text = new('\u00e4', 1_000_000);
		string page = CreatePage(new JsonObject
		{
			["html"] = $"<meta charset='utf-8'><script>addEventListener('browsingway', e => browsingway.postMessage(e.detail))</script><!--{text}-->"
		}.ToJsonString());
		List<JsonObject> events = Listen($"Page.Event.{page}");
		WaitForEvent(events, "loaded");

		// Escaped it would be larger than the limit
		string message = new('\u00e4', 170_000);
		Succeed("Page.Action", new JsonObject { ["page"] = page, ["action"] = "postMessage", ["message"] = message }.ToJsonString());

		Assert.Equal(message, WaitForEvent(events, "message")["message"]!.ToString());
		JsonObject answer = Call("Page.Action", new JsonObject { ["page"] = page, ["action"] = "postMessage", ["message"] = new string('a', 1_100_000) }.ToJsonString());
		Assert.Equal("message", answer["field"]!.ToString());
	}

	[RendererFact]
	public void WindowsShowThePageAndTakeInput()
	{
		Allow();
		string page = CreatePage(
			"""
			{
				"html": "<body style='margin: 0; background: white'>text<script>for (const e of ['mousedown', 'keydown']) addEventListener(e, () => browsingway.postMessage(e))</script>",
				"window": { "x": 700, "y": 50, "width": 500, "height": 300, "locked": true }
			}
			""");
		List<JsonObject> events = Listen($"Page.Event.{page}");
		WaitForEvent(events, "loaded");
		Run(0.5);

		// The cursor of the page is not known until the mouse was inside
		ImGui.GetIO().AddMousePosEvent(800, 150);
		Run(0.3);
		Click();
		WaitUntil(() => events.Exists(e => e["message"]?.ToString() == "mousedown"), "the click has arrived");
		Assert.True(Pages.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
		WaitUntil(() => events.Exists(e => e["message"]?.ToString() == "keydown"), "the key has arrived");

		JsonObject texture = Succeed("Page.GetTexture", $$"""{ "page": "{{page}}" }""");
		Assert.Equal((500, 300), ((int)texture["width"]!, (int)texture["height"]!));

		// The keyboard belongs to the game as soon as the window is hidden
		Succeed("Page.Update", $$"""{ "page": "{{page}}", "window": { "visible": false } }""");
		Run(0.1);
		Assert.False(Pages.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);

		Succeed("Page.Update", $$"""{ "page": "{{page}}", "window": null }""");
		Run(0.1);
		Assert.Empty(WindowSystem.Windows);
		Assert.Single(Pages.Pages);
	}

	[RendererFact]
	public void WindowsCanBeAddedLaterAndPlaced()
	{
		Allow();
		string page = CreatePage("""{ "html": "<body style='background: white'>", "name": "Map" }""");
		WaitUntil(() => (long)Succeed("Page.GetTexture", $$"""{ "page": "{{page}}" }""")["texture"]! != 0, "there is a picture");

		Succeed("Page.Update", $$"""{ "page": "{{page}}", "window": { "placement": "anchored", "anchor": "bottomRight", "width": 25, "height": 50 } }""");
		Run(0.1);

		PageWindow window = Assert.IsType<PageWindow>(Assert.Single(WindowSystem.Windows));
		Vector2 screen = ImGui.GetMainViewport().Size;
		Assert.EndsWith($"###BrowsingwayPage-{PluginName}-Map", window.WindowName);
		Assert.Equal(screen * new Vector2(0.75f, 0.5f), window.Position);
		WaitUntil(() => Math.Abs((int)Succeed("Page.GetTexture", $$"""{ "page": "{{page}}" }""")["width"]! - screen.X / 4) < 2, "the page has the size of the window");

		// Two windows can't share an ID
		CreatePage("""{ "html": "", "name": "Map", "window": {} }""");
		Assert.Equal(2, WindowSystem.Windows.Select(w => w.WindowName).Distinct().Count());
		Run(0.1);
	}

	[RendererFact]
	public void PagesCanBeRemovedWhileTheyAreDrawn()
	{
		Allow();
		for (int i = 0; i < 5; i++)
		{
			string page = CreatePage("""{ "html": "<body style='background: white'>", "window": {} }""");
			bool isDrawn = false;
			DrawContent = () => isDrawn = (bool)Succeed("Page.Draw", $$"""{ "page": "{{page}}", "width": 300, "height": 200 }""")["drawn"]!;
			WaitUntil(() => isDrawn, "the page is drawn");

			DrawContent = () =>
			{
				Succeed("Page.Draw", $$"""{ "page": "{{page}}", "width": 300, "height": 200 }""");
				Succeed("Page.Remove", $$"""{ "page": "{{page}}" }""");
				DrawContent = null;
			};
			Run(0.1);
		}

		Assert.Empty(Pages.Pages);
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