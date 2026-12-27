using Browsingway.Dev.Support;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Text.SeStringHandling;
using Dalamud.Game.Text.SeStringHandling.Payloads;
using System.Collections.Concurrent;
using System.Numerics;

namespace Browsingway.Dev.Host;

/// <summary>
/// Window to change the game state and to run commands.
/// </summary>
internal sealed class ControlPanel
{
	private const int _maxLogLines = 200;

	// Chromium complains about missing Google services in every debug build
	private static readonly string[] _chromiumNoise = ["google_apis\\gcm", "external_registry_loader"];

	private readonly FakeDalamud _dalamud;
	private readonly PluginHost _plugins;
	private readonly ConcurrentQueue<string> _log = new();
	private string _command = "/bw ";
	private string _chatMessage = "Look at https://github.com/Styr1x/Browsingway!";
	private SeString? _lastChatMessage;

	public ControlPanel(FakeDalamud dalamud, PluginHost plugins)
	{
		_dalamud = dalamud;
		_plugins = plugins;
		_dalamud.LogWritten += line =>
		{
			if (_chromiumNoise.Any(line.Contains)) return;

			_log.Enqueue(line);
			while (_log.Count > _maxLogLines) _log.TryDequeue(out _);
		};
	}

	public bool IsUiHidden { get; private set; }

	public void Draw()
	{
		ImGui.SetNextWindowPos(new Vector2(1200, 20), ImGuiCond.FirstUseEver);
		ImGui.SetNextWindowSize(new Vector2(380, 560), ImGuiCond.FirstUseEver);
		if (ImGui.Begin("Development"))
		{
			DrawGameState();
			ImGui.Separator();
			DrawPlugins();
			ImGui.Separator();
			DrawActions();
			ImGui.Separator();
			DrawChat();
			ImGui.Separator();
			DrawLog();
		}

		ImGui.End();
	}

	private void DrawGameState()
	{
		bool isInCombat = _dalamud.IsInCombat;
		if (ImGui.Checkbox("In combat", ref isInCombat)) _dalamud.IsInCombat = isInCombat;

		ImGui.SameLine();
		bool isInPvP = _dalamud.IsInPvP;
		if (ImGui.Checkbox("In PvP", ref isInPvP)) _dalamud.IsInPvP = isInPvP;

		ImGui.SameLine();
		bool isInDuty = _dalamud.DutyCondition != null;
		if (ImGui.Checkbox("In duty", ref isInDuty)) _dalamud.DutyCondition = isInDuty ? ConditionFlag.BoundByDuty : null;

		bool isLoggedIn = _dalamud.IsLoggedIn;
		if (ImGui.Checkbox("Logged in", ref isLoggedIn)) _dalamud.IsLoggedIn = isLoggedIn;

		ImGui.SameLine();
		bool isActRunning = _dalamud.IsActRunning;
		if (ImGui.Checkbox("ACT", ref isActRunning)) _dalamud.IsActRunning = isActRunning;
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("The plugin only checks this every 2000 frames");

		ImGui.SameLine();
		bool isUiHidden = IsUiHidden;
		if (ImGui.Checkbox("Plugin UI hidden", ref isUiHidden)) IsUiHidden = isUiHidden;

		ImGuiIOPtr io = ImGui.GetIO();
		float scale = io.FontGlobalScale;
		if (ImGui.SliderFloat("UI scale", ref scale, 0.5f, 3f, "%.2f")) io.FontGlobalScale = scale;
	}

	private void DrawPlugins()
	{
		bool isBrowsingwayEnabled = _plugins.IsBrowsingwayEnabled;
		if (ImGui.Checkbox("Browsingway", ref isBrowsingwayEnabled)) _plugins.IsBrowsingwayEnabled = isBrowsingwayEnabled;
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Loads or unloads the plugin");

		ImGui.SameLine();
		bool isSampleEnabled = _plugins.IsSampleEnabled;
		if (ImGui.Checkbox("Sample", ref isSampleEnabled)) _plugins.IsSampleEnabled = isSampleEnabled;
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Loads or unloads the plugin that uses the API");

		ImGui.SameLine();
		if (ImGui.Button("Open sample")) Run("/bwsample");
	}

	private void DrawActions()
	{
		if (ImGui.Button("Browser")) Run("/bw browser");
		ImGui.SameLine();
		if (ImGui.Button("Settings")) Run("/bw config");
		ImGui.SameLine();
		if (ImGui.Button("Restart renderer")) Run("/bw dev restart");
		ImGui.SameLine();
		if (ImGui.Button("Debug renderer")) Run("/bw dev restart wait");

		ImGui.SetNextItemWidth(-1);
		if (ImGui.InputText("##Command", ref _command, 500, ImGuiInputTextFlags.EnterReturnsTrue)) Run(_command);
	}

	private void DrawChat()
	{
		ImGui.SetNextItemWidth(-1);
		if (ImGui.InputTextWithHint("##Chat", "Chat message", ref _chatMessage, 500, ImGuiInputTextFlags.EnterReturnsTrue))
		{
			_lastChatMessage = _dalamud.ReceiveChatMessage(new SeString(new TextPayload(_chatMessage)));
		}

		if (_lastChatMessage == null)
		{
			ImGui.TextDisabled("Press enter to send, links are listed here");
			return;
		}

		foreach ((int index, SeString link) in FakeDalamud.GetLinks(_lastChatMessage).Index())
		{
			if (ImGui.SmallButton($"{link.TextValue}##{index}")) _dalamud.ClickLink(link);
		}
	}

	private void Run(string command)
	{
		if (!_dalamud.RunCommand(command)) _log.Enqueue($"Unknown command: {command}");
	}

	private void DrawLog()
	{
		ImGui.BeginChild("Log");
		foreach (string line in _log)
		{
			ImGui.TextWrapped(line);
		}

		if (ImGui.GetScrollY() >= ImGui.GetScrollMaxY()) ImGui.SetScrollHereY(1);
		ImGui.EndChild();
	}
}
