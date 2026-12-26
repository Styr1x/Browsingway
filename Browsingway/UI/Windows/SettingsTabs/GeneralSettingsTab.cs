using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;

namespace Browsingway.UI.Windows.SettingsTabs;

internal class GeneralSettingsTab
{
	private readonly Configuration _config;

	// Edit state, _config is not modified until ApplyChanges
	private RenderingBackend _backend;
	private bool _openLinksFromChat;
	internal string _browserStartPage = "";
	private bool _allowEphemeralWindows;
	private bool _allowConfigChanges;

	public GeneralSettingsTab(Configuration config)
	{
		_config = config;
		RevertChanges();
	}

	public bool IsDirty()
	{
		return _backend != _config.Backend
			|| _openLinksFromChat != _config.OpenLinksFromChat
			|| _browserStartPage != _config.BrowserStartPage
			|| _allowEphemeralWindows != _config.AllowEphemeralWindows
			|| _allowConfigChanges != _config.AllowConfigChanges;
	}

	public void ApplyChanges()
	{
		_config.Backend = _backend;
		_config.OpenLinksFromChat = _openLinksFromChat;
		_config.BrowserStartPage = _browserStartPage;
		_config.AllowEphemeralWindows = _allowEphemeralWindows;
		_config.AllowConfigChanges = _allowConfigChanges;
	}

	public void RevertChanges()
	{
		_backend = _config.Backend;
		_openLinksFromChat = _config.OpenLinksFromChat;
		_browserStartPage = _config.BrowserStartPage;
		_allowEphemeralWindows = _config.AllowEphemeralWindows;
		_allowConfigChanges = _config.AllowConfigChanges;
	}

	public void Draw()
	{
		// General Settings
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "General");
		ImGui.Spacing();
		
		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		// Rendering Backend
		ImGui.Text("Rendering Backend");
		ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
		if (ImGui.BeginCombo("##Backend", _backend.ToString()))
		{
			foreach (var backend in Enum.GetValues<RenderingBackend>())
			{
				if (ImGui.Selectable(backend.ToString(), _backend == backend))
				{
					_backend = backend;
				}
			}
			ImGui.EndCombo();
		}

		ImGuiHelpers.ScaledDummy(10);
		ImGui.Unindent();

		// Browser Settings
		ImGui.Separator();
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "Browser");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		ImGui.Checkbox("Open links from chat", ref _openLinksFromChat);
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("If enabled, new links posted in chat become clickable and get opened in the Browser.");
		}

		ImGuiHelpers.ScaledDummy(5);

		ImGui.Text("Start page");
		ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
		ImGui.InputText("##StartPage", ref _browserStartPage, 2048);
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("Default website to open when creating a new tab.");
		}

		ImGuiHelpers.ScaledDummy(10);
		ImGui.Unindent();

		// IPC Settings
		ImGui.Separator();
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "IPC");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		ImGui.Checkbox("Allow ephemeral window creation", ref _allowEphemeralWindows);
		ImGui.Checkbox("Allow configuration changes", ref _allowConfigChanges);

		ImGuiHelpers.ScaledDummy(10);
		ImGui.Unindent();

		ImGui.Separator();
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "Command Help");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "/bw config");
		ImGui.TextWrapped("Open this configuration window.");

		ImGuiHelpers.ScaledDummy(10);

		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "/bw overlay [name] [setting] [value]");
		ImGui.TextWrapped(
			"Change a setting for an overlay.\n\n" +
			"Settings:\n" +
			"  url <string>            - Set overlay URL\n" +
			"  visibility <value>      - Set visibility (visible/hidden/disabled)\n" +
			"  muted <bool>            - Mute/unmute audio\n" +
			"  locked <bool>           - Lock position/size\n" +
			"  typethrough <bool>      - Pass keyboard input\n" +
			"  clickthrough <bool>     - Pass mouse input\n" +
			"  fullscreen <bool>       - Fullscreen mode\n" +
			"  reload                  - Reload the overlay\n\n" +
			"Boolean values: on, off, toggle");

		ImGui.Unindent();
	}
}
