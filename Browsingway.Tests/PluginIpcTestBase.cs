using Browsingway.Dev.Support;
using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// Uses the IPC functions the way another plugin does.
/// </summary>
public abstract class PluginIpcTestBase : UiTest
{
	protected const string PluginName = "Test.Plugin";

	private readonly IDalamudPluginInterface _plugin;

	protected PluginIpcTestBase(RendererFixture fixture) : base(fixture)
	{
		_plugin = Dalamud.CreatePluginInterface(PluginName, "Test Plugin");
		Permissions = new PluginPermissions(Config, () => PermissionSaves++);
		WebContents = new PluginWebContentManager(Dalamud.Services, fixture.RenderProcess, Overlays, WindowSystem, DevPaths.PluginDir,
			plugin => Permissions.Get(plugin) == PermissionState.Granted);
		Ipc = CreateService();
	}

	private protected PluginPermissions Permissions { get; }
	private protected PluginWebContentManager WebContents { get; }
	private protected PluginIpcService Ipc { get; set; }
	private protected List<(OverlayConfiguration Overlay, string Plugin)> Suggestions { get; } = [];
	protected int PermissionSaves { get; private set; }

	/// <summary>Drawn in every frame, inside of a window.</summary>
	protected Action? DrawContent { get; set; }

	protected Vector2 DrawPos { get; private set; }
	protected override Vector2 ContentPos => DrawPos;

	private protected PluginIpcService CreateService() => new(Dalamud.Services, WebContents, Permissions, (overlay, plugin) => Suggestions.Add((overlay, plugin)));

	protected override void DisposeWindow()
	{
		Ipc.Dispose();
		WebContents.Dispose();
	}

	private protected void Allow() => Permissions.Set(new CallingPlugin(PluginName, "Test Plugin"), true);

	private protected JsonObject Call(string function, string json, IDalamudPluginInterface? plugin = null) =>
		JsonNode.Parse((plugin ?? _plugin).GetIpcSubscriber<string, string>($"Browsingway.{function}").InvokeFunc(json))!.AsObject();

	/// <summary>
	/// Calls a function that has to work, and returns the answer.
	/// </summary>
	protected JsonObject Succeed(string function, string json)
	{
		JsonObject answer = Call(function, json);
		Assert.True((bool)answer["success"]!, answer.ToJsonString());
		Assert.False(answer.ContainsKey("ignoredFields"), answer.ToJsonString());
		return answer;
	}

	protected string CreateWebContent(string json) => Succeed("WebContent.Create", json)["webContent"]!.ToString();

	protected List<JsonObject> Listen(string channel)
	{
		List<JsonObject> messages = [];
		_plugin.GetIpcSubscriber<string, object>($"Browsingway.{channel}").Subscribe(json => messages.Add(JsonNode.Parse(json)!.AsObject()));
		return messages;
	}

	protected JsonObject WaitForEvent(List<JsonObject> events, string name, int seconds = 10)
	{
		WaitUntil(() => events.Exists(e => e["event"]!.ToString() == name), $"event {name}", seconds);
		return events.Find(e => e["event"]!.ToString() == name)!;
	}

	protected override void Draw()
	{
		ImGui.SetNextWindowPos(new Vector2(100, 100));
		ImGui.SetNextWindowSize(new Vector2(600, 400));
		ImGui.Begin("Window of another plugin");
		DrawPos = ImGui.GetCursorScreenPos();
		DrawContent?.Invoke();
		ImGui.End();
		DrawWebContentWindows();
	}

	protected void DrawWebContentWindows()
	{
		// Dalamud's window system needs services of a running game, this is the relevant part of it
		foreach (PluginWebContentWindow window in WindowSystem.Windows.OfType<PluginWebContentWindow>().ToArray())
		{
			if (!window.DrawConditions()) continue;

			window.PreDraw();
			if (window.Position != null) ImGui.SetNextWindowPos(window.Position.Value, window.PositionCondition);
			if (window.Size != null) ImGui.SetNextWindowSize(window.Size.Value, window.SizeCondition);
			if (ImGui.Begin(window.WindowName, window.Flags)) window.Draw();
			ImGui.End();
			window.PostDraw();
		}
	}
}