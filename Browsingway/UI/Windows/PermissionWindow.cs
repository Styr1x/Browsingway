using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Browsingway.UI.Windows;

/// <summary>
/// Asks the user whether another plugin may show web content. Closing it postpones the answer.
/// </summary>
internal sealed class PermissionWindow : Window, IDisposable
{
	private readonly PluginPermissions _permissions;

	public PermissionWindow(PluginPermissions permissions)
		: base("Browsingway###BrowsingwayPermission", ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings)
	{
		_permissions = permissions;
		_permissions.QuestionAdded += OnQuestionAdded;
		RespectCloseHotkey = false;
	}

	public void Dispose() => _permissions.QuestionAdded -= OnQuestionAdded;

	private void OnQuestionAdded() => IsOpen = true;

	public override bool DrawConditions() => _permissions.NextQuestion != null;

	public override void PreDraw()
	{
		ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
	}

	public override void Draw()
	{
		if (_permissions.NextQuestion is not { } plugin) return;

		ImGui.PushTextWrapPos(400 * ImGuiHelpers.GlobalScale);
		ImGui.TextColored(new Vector4(1f, 0.8f, 0f, 1f), $"Allow {plugin.Name} to show web content?");
		ImGui.Spacing();
		ImGui.TextWrapped("The plugin uses Browsingway to show websites or its own pages in the game. You can change your answer in the settings of Browsingway.");
		ImGui.PopTextWrapPos();
		ImGuiHelpers.ScaledDummy(5);

		if (ImGui.Button("Allow"))
		{
			_permissions.Set(plugin, true);
		}

		ImGui.SameLine();
		if (ImGui.Button("Don't allow"))
		{
			_permissions.Set(plugin, false);
		}
	}

	public override void OnClose()
	{
		if (_permissions.NextQuestion is not { } plugin) return;

		_permissions.Dismiss(plugin);
		if (_permissions.NextQuestion != null) IsOpen = true;
	}
}