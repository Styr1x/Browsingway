using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using System.Numerics;

namespace Browsingway.UI.Windows.SettingsTabs;

internal class GeneralSettingsTab
{
	private const string _chatLinkWarningPopup = "Open links from chat?";

	private readonly Configuration _config;
	private readonly PluginPermissions _permissions;
	private readonly Func<string, bool> _isPluginInstalled;
	private readonly Func<FrameTransport?>? _getAutoTransport;

	// Edit state, _config is not modified until ApplyChanges
	private RenderingBackend _backend;
	internal FrameTransportSetting _frameTransport;
	internal bool _openLinksFromChat;
	internal bool _onlyAllowedSites;
	internal readonly List<string> _allowedSites = [];
	private string _newSite = "";
	internal string _browserStartPage = "";
	internal readonly Dictionary<string, bool> _pluginPermissions = []; // without the removed ones

	/// <param name="isPluginInstalled">Gets the internal name of another plugin.</param>
	/// <param name="getAutoTransport">Gets how the frame data is transported with "Automatic", null if that isn't known yet.</param>
	public GeneralSettingsTab(Configuration config, PluginPermissions permissions, Func<string, bool> isPluginInstalled, Func<FrameTransport?>? getAutoTransport = null)
	{
		_config = config;
		_permissions = permissions;
		_isPluginInstalled = isPluginInstalled;
		_getAutoTransport = getAutoTransport;
		RevertChanges();
	}

	public bool IsDirty()
	{
		return _backend != _config.Backend
			|| _frameTransport != _config.FrameTransport
			|| _openLinksFromChat != _config.OpenLinksFromChat
			|| _browserStartPage != _config.BrowserStartPage
			|| _onlyAllowedSites != _config.OnlyAllowedSites
			|| !_allowedSites.SequenceEqual(_config.AllowedSites)
			|| _config.PluginPermissions.Exists(p => !_pluginPermissions.TryGetValue(p.InternalName, out bool isAllowed) || isAllowed != p.IsAllowed);
	}

	public void ApplyChanges()
	{
		_config.Backend = _backend;
		_config.FrameTransport = _frameTransport;
		_config.OpenLinksFromChat = _openLinksFromChat;
		_config.BrowserStartPage = _browserStartPage;
		_config.OnlyAllowedSites = _onlyAllowedSites;
		_config.AllowedSites.Clear();
		_config.AllowedSites.AddRange(_allowedSites);
		foreach (PluginPermission permission in _config.PluginPermissions.ToArray())
		{
			if (_pluginPermissions.TryGetValue(permission.InternalName, out bool isAllowed))
			{
				_permissions.Set(new CallingPlugin(permission.InternalName, permission.Name), isAllowed);
			}
			else
			{
				_permissions.Remove(permission.InternalName);
			}
		}
	}

	public void RevertChanges()
	{
		_backend = _config.Backend;
		_frameTransport = _config.FrameTransport;
		_openLinksFromChat = _config.OpenLinksFromChat;
		_browserStartPage = _config.BrowserStartPage;
		_onlyAllowedSites = _config.OnlyAllowedSites;
		_allowedSites.Clear();
		_allowedSites.AddRange(_config.AllowedSites);
		_pluginPermissions.Clear();
		foreach (PluginPermission permission in _config.PluginPermissions)
		{
			_pluginPermissions[permission.InternalName] = permission.IsAllowed;
		}
	}

	/// <summary>
	/// Called when a site was allowed from the browser window. Pending edits are kept.
	/// </summary>
	public void OnSiteAllowed(string site)
	{
		if (!_allowedSites.Contains(site)) _allowedSites.Add(site);
	}

	/// <summary>
	/// Called when the user has answered the question of a plugin, or an answer was removed. Pending edits are kept.
	/// </summary>
	public void OnPermissionChanged(string internalName)
	{
		PermissionState state = _permissions.Get(internalName);
		if (state == PermissionState.Undecided) _pluginPermissions.Remove(internalName);
		else _pluginPermissions[internalName] = state == PermissionState.Granted;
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
		if (ImGui.BeginCombo("##Backend", GetBackendDisplayName(_backend)))
		{
			foreach (var backend in Enum.GetValues<RenderingBackend>())
			{
				if (ImGui.Selectable(GetBackendDisplayName(backend), _backend == backend))
				{
					_backend = backend;
				}
			}
			ImGui.EndCombo();
		}

		ImGui.SameLine();
		ImGui.TextDisabled("?");
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip($"Chromium Embedded Framework, active version:\n{DependencyManager._cefVersion}");
		}

		ImGuiHelpers.ScaledDummy(5);
		ImGui.Text("Frame transport");
		ImGui.SetNextItemWidth(150 * ImGuiHelpers.GlobalScale);
		if (ImGui.BeginCombo("##FrameTransport", GetTransportDisplayName(_frameTransport)))
		{
			foreach (FrameTransportSetting transport in Enum.GetValues<FrameTransportSetting>())
			{
				if (ImGui.Selectable(GetTransportDisplayName(transport), _frameTransport == transport))
				{
					_frameTransport = transport;
				}
			}

			ImGui.EndCombo();
		}

		ImGui.SameLine();
		ImGui.TextDisabled("?");
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip(GetTransportHelp());
		}

		ImGuiHelpers.ScaledDummy(10);
		ImGui.Unindent();

		// Browser Settings
		ImGui.Separator();
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "Browser");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		ImGui.Text("Start page");
		ImGui.SetNextItemWidth(300 * ImGuiHelpers.GlobalScale);
		ImGui.InputText("##StartPage", ref _browserStartPage, 2048);
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("Default website to open when creating a new tab.");
		}

		ImGuiHelpers.ScaledDummy(5);
		DrawChatLinks();
		DrawAllowedSites();

		ImGuiHelpers.ScaledDummy(10);
		ImGui.Unindent();

		// Other plugins
		ImGui.Separator();
		ImGui.TextColored(new Vector4(0.4f, 0.8f, 1f, 1f), "Plugins");
		ImGui.Spacing();

		ImGui.Indent();
		ImGuiHelpers.ScaledDummy(5);

		DrawPluginPermissions();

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
			"  hidden <bool>           - Hide or show the overlay\n" +
			"  disabled <bool>         - Stop or start the overlay\n" +
			"  muted <bool>            - Mute/unmute audio\n" +
			"  locked <bool>           - Lock position/size\n" +
			"  typethrough <bool>      - Pass keyboard input\n" +
			"  clickthrough <bool>     - Pass mouse input\n" +
			"  fullscreen <bool>       - Fullscreen mode\n" +
			"  reload                  - Reload the overlay\n\n" +
			"Boolean values: on, off, toggle");

		ImGui.Unindent();
	}

	internal string GetTransportHelp()
	{
		string help = "How the frame data of the pages gets into the game.\n"
			+ "Shared textures are the fastest way, but don't work with every version of Wine or Proton.\n"
			+ "Shared memory works everywhere, but costs some performance.\n"
			+ "Automatic uses shared textures if they work. Try shared memory if overlays stay empty.";
		if (_frameTransport != FrameTransportSetting.Auto)
		{
			return help;
		}

		return help + "\n\n" + _getAutoTransport?.Invoke() switch
		{
			FrameTransport.SharedTexture => "Automatic currently uses: shared textures",
			FrameTransport.SharedMemory => "Automatic currently uses: shared memory, the game can't use the textures of the render process",
			_ => "Automatic decides as soon as the render process has started."
		};
	}

	private static string GetTransportDisplayName(FrameTransportSetting transport) => transport switch
	{
		FrameTransportSetting.Auto => "Automatic",
		FrameTransportSetting.SharedTexture => "Shared textures",
		FrameTransportSetting.SharedMemory => "Shared memory",
		_ => transport.ToString()
	};

	private static string GetBackendDisplayName(RenderingBackend backend) => backend switch
	{
		RenderingBackend.CEF => "CEF (latest)",
		_ => backend.ToString()
	};

	private void DrawPluginPermissions()
	{
		if (_pluginPermissions.Count == 0)
		{
			ImGui.TextDisabled("No other plugin may show web content yet.");
			return;
		}

		ImGui.Text("These plugins may show web content:");
		foreach (PluginPermission permission in _config.PluginPermissions)
		{
			if (!_pluginPermissions.TryGetValue(permission.InternalName, out bool isAllowed)) continue;

			if (ImGui.Button($"Remove##{permission.InternalName}")) _pluginPermissions.Remove(permission.InternalName);
			if (ImGui.IsItemHovered()) ImGui.SetTooltip("Forgets your answer, the plugin has to ask you again.");

			ImGui.SameLine();
			if (ImGui.Checkbox($"{permission.Name}##{permission.InternalName}", ref isAllowed))
			{
				_pluginPermissions[permission.InternalName] = isAllowed;
			}

			if (!_isPluginInstalled(permission.InternalName))
			{
				ImGui.SameLine();
				ImGui.TextDisabled("(not installed)");
			}
		}
	}

	private void DrawChatLinks()
	{
		bool enabled = _openLinksFromChat;
		if (ImGui.Checkbox("Open links from chat", ref enabled))
		{
			if (enabled)
			{
				ImGui.OpenPopup(_chatLinkWarningPopup);
			}
			else
			{
				_openLinksFromChat = false;
			}
		}

		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("If enabled, new links posted in chat become clickable and get opened in the Browser.");
		}

		DrawChatLinkWarning();
	}

	private void DrawChatLinkWarning()
	{
		ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
		if (!ImGui.BeginPopupModal(_chatLinkWarningPopup, ImGuiWindowFlags.AlwaysAutoResize))
		{
			return;
		}

		ImGui.PushTextWrapPos(480 * ImGuiHelpers.GlobalScale);
		ImGui.TextColored(new Vector4(1f, 0.8f, 0f, 1f), "Links in chat come from other players and can lead to harmful websites.");
		ImGui.Spacing();
		ImGui.TextWrapped("The browser of Browsingway protects you less than a normal one. It only gets security updates together with the plugin, " +
			"and it isolates websites less strictly from your PC.");
		if (!_onlyAllowedSites)
		{
			ImGui.Spacing();
			ImGui.TextWrapped("Recommended: only open allowed sites. The browser then asks you before it opens any other site.");
		}

		ImGui.PopTextWrapPos();
		ImGuiHelpers.ScaledDummy(5);
		ImGui.Separator();
		ImGuiHelpers.ScaledDummy(5);

		if (!_onlyAllowedSites)
		{
			if (ImGui.Button("Enable, only allowed sites"))
			{
				_openLinksFromChat = true;
				_onlyAllowedSites = true;
				ImGui.CloseCurrentPopup();
			}

			ImGui.SameLine();
		}

		if (ImGui.Button(_onlyAllowedSites ? "Enable" : "Enable for all sites"))
		{
			_openLinksFromChat = true;
			ImGui.CloseCurrentPopup();
		}

		ImGui.SameLine();
		if (ImGui.Button("Cancel"))
		{
			ImGui.CloseCurrentPopup();
		}

		ImGui.EndPopup();
	}

	private void DrawAllowedSites()
	{
		ImGui.Checkbox("Only open allowed sites", ref _onlyAllowedSites);
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("The Browser asks before it opens any other site.\nAllowed sites can still show content of other sites, e.g. ads.\nOverlays are not affected.");
		}

		if (!_onlyAllowedSites)
		{
			return;
		}

		ImGui.Indent();
		if (_allowedSites.Count == 0)
		{
			ImGui.TextDisabled("No sites yet. Your start page is always allowed.");
		}

		string? siteToRemove = null;
		foreach (string site in _allowedSites)
		{
			if (ImGui.SmallButton($"Remove##{site}")) siteToRemove = site;
			ImGui.SameLine();
			ImGui.Text(site);
		}

		if (siteToRemove != null) _allowedSites.Remove(siteToRemove);

		ImGui.SetNextItemWidth(220 * ImGuiHelpers.GlobalScale);
		bool add = ImGui.InputTextWithHint("##NewSite", "example.com", ref _newSite, 500, ImGuiInputTextFlags.EnterReturnsTrue);
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("Includes all subdomains, e.g. www.example.com");
		}

		ImGui.SameLine();
		string? newSite = UrlFilter.GetSite(_newSite);
		using (ImRaii.Disabled(newSite == null))
		{
			add |= ImGui.Button("Add");
		}

		if (add && newSite != null)
		{
			OnSiteAllowed(newSite);
			_newSite = "";
		}

		ImGui.Unindent();
	}
}