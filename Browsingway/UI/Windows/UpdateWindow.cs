using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Browsingway.UI.Windows;

/// <summary>
/// Tells users of 1.x once what is different in 2.0.
/// </summary>
internal sealed class UpdateWindow : Window
{
	private const string _whatsNewUrl = "https://github.com/Styr1x/Browsingway#whats-new-in-20";

	private readonly Configuration _config;
	private readonly Action _saveConfig;
	private readonly Action _openSettings;
	private readonly Action<string> _openUrl;
	private readonly string? _backupName;

	/// <param name="backup">Copy of the old settings.</param>
	public UpdateWindow(Configuration config, FileInfo backup, Action saveConfig, Action openSettings, Action<string> openUrl)
		: base("Browsingway 2.0###BrowsingwayUpdate", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings)
	{
		_config = config;
		_saveConfig = saveConfig;
		_openSettings = openSettings;
		_openUrl = openUrl;
		_backupName = backup.Exists ? backup.Name : null;
		RespectCloseHotkey = false;
		IsOpen = config.IsUpdateNoticePending;
	}

	public override void PreDraw()
	{
		ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
	}

	public override void Draw()
	{
		ImGui.PushTextWrapPos(480 * ImGuiHelpers.GlobalScale);
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "Browsingway has been updated to 2.0");
		ImGui.Spacing();
		ImGui.TextWrapped("Nearly everything has been rewritten. Your overlays were taken over, but please check them:");
		ImGuiHelpers.ScaledDummy(3);
		DrawPoint("The ACT optimizations, \"Hide out of combat\" and \"Hide in PvP\" are visibility rules now.");
		DrawPoint("Half transparent overlays look brighter than before. Reduce the opacity if you don't like it.");
		DrawPoint("New: a browser window with tabs. Open it with /bw browser.");
		if (_backupName != null)
		{
			DrawPoint($"Your old settings were saved as {_backupName}, in the same directory as before.");
		}

		ImGui.PopTextWrapPos();
		ImGuiHelpers.ScaledDummy(5);

		if (ImGui.Button("Open settings")) _openSettings();
		ImGui.SameLine();
		if (ImGui.Button("What's new")) _openUrl(_whatsNewUrl);
		if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens the page of Browsingway on GitHub in the browser window");
		ImGui.SameLine();
		if (ImGui.Button("Close")) IsOpen = false;
	}

	private static void DrawPoint(string text)
	{
		ImGui.Bullet();
		ImGui.SameLine();
		ImGui.TextWrapped(text);
	}

	public override void OnClose()
	{
		_config.IsUpdateNoticePending = false;
		_saveConfig();
	}
}
