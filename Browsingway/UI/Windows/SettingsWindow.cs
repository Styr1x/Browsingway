using Browsingway.Common.Ipc;
using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Browsingway.UI.Windows.SettingsTabs;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Browsingway.UI.Windows;

/// <summary>
/// Settings window with tabbed layout.
/// Layout: Left sidebar (logo/stats) | Main area (Settings tab / Overlays tab)
/// </summary>
internal sealed partial class SettingsWindow : Window, IDisposable
{
	[GeneratedRegex(@"\s+")]
	private static partial Regex WhitespaceRegex();

	private readonly ServiceContainer _services;
	private readonly OverlayManager _overlayManager;
	private readonly Func<bool> _getActAvailable;
	private readonly ISharedImmediateTexture? _logoTexture;
	private readonly string _version;

	private readonly Configuration _config;

	// Tabs
	private enum MainTab { Settings, Overlays }

	private MainTab _currentTab = MainTab.Settings;

	private readonly GeneralSettingsTab _generalTab;
	private readonly OverlaySettingsTab _overlayTab;
	private readonly ISharedImmediateTexture? _warningTexture;
	private readonly AllowedSites _allowedSites;
	private readonly PluginPermissions _permissions;
	private bool _selectOverlaysTab;

	/// <summary>
	/// Raised to open the page of an overlay in the browser window.
	/// </summary>
	public event Action<OverlayConfiguration>? OpenInBrowserRequested;

	/// <summary>
	/// Raised after the user has saved the settings.
	/// </summary>
	public event Action? Saved;

	// Layout constants
	private static float SidebarWidth => 120f * ImGuiHelpers.GlobalScale;

	public SettingsWindow(
		ServiceContainer services,
		OverlayManager overlayManager,
		Configuration config,
		Func<bool> getActAvailable,
		string pluginDir,
		AllowedSites allowedSites,
		PluginPermissions permissions,
		Func<FrameTransport?>? getAutoTransport = null)
		: base("Browsingway Settings###BrowsingwaySettings")
	{
		_services = services;
		_overlayManager = overlayManager;
		_config = config;
		_getActAvailable = getActAvailable;

		// Load textures
		_logoTexture = _services.TextureProvider.GetFromFile(Path.Combine(pluginDir, "icon.png"));
		_warningTexture = _services.TextureProvider.GetFromFile(Path.Combine(pluginDir, "dead.png"));

		// Get version from assembly
		var assembly = Assembly.GetExecutingAssembly();
		_version = assembly.GetName().Version?.ToString(3) ?? "1.0.0";

		// Initialize tabs
		_generalTab = new GeneralSettingsTab(_config, permissions,
			internalName => _services.PluginInterface.InstalledPlugins.Any(p => p.InternalName == internalName), getAutoTransport);
		_allowedSites = allowedSites;
		_allowedSites.SiteAdded += _generalTab.OnSiteAllowed;
		_permissions = permissions;
		_permissions.Changed += _generalTab.OnPermissionChanged;
		_overlayTab = new OverlaySettingsTab(_config, _overlayManager, _getActAvailable, _warningTexture);
		_overlayTab.OpenInBrowserRequested += overlay => OpenInBrowserRequested?.Invoke(overlay);

		SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(600, 400), MaximumSize = new Vector2(1200, 800) };

		_services.PluginInterface.UiBuilder.OpenConfigUi += Open;
	}

	public void Dispose()
	{
		_services.PluginInterface.UiBuilder.OpenConfigUi -= Open;
		_allowedSites.SiteAdded -= _generalTab.OnSiteAllowed;
		_permissions.Changed -= _generalTab.OnPermissionChanged;
	}

	public void Open() => IsOpen = true;

	/// <summary>
	/// Shows a new overlay that another plugin suggests. It is only stored if the user saves it.
	/// </summary>
	public void SuggestOverlay(OverlayConfiguration overlay, string pluginName)
	{
		_overlayTab.AddSuggestion(overlay, pluginName);
		_selectOverlaysTab = true;
		IsOpen = true;
		BringToFront();
	}

	public override void OnClose()
	{
		_overlayTab.CloseEditors();
		base.OnClose();
	}

	public override void Draw()
	{
		bool dirty = IsDirty();
		WindowName = dirty ? "Browsingway Settings *###BrowsingwaySettings" : "Browsingway Settings###BrowsingwaySettings";

		float windowHeight = ImGui.GetContentRegionAvail().Y;
		float padding = 10.0f * ImGuiHelpers.GlobalScale;
		float bottomBarHeight = ImGui.GetFrameHeightWithSpacing() + (padding * 2) + ImGui.GetStyle().ItemSpacing.Y;

		// Main layout: Sidebar | Content
		RenderSidebar(windowHeight - bottomBarHeight);

		ImGui.SameLine();

		// Content area
		ImGui.BeginChild("ContentArea", new Vector2(0, windowHeight - bottomBarHeight));
		RenderTabBar();
		RenderTabContent();
		ImGui.EndChild();

		// Bottom bar with Save/Revert
		RenderBottomBar(dirty);
	}

	private void RenderSidebar(float height)
	{
		ImGui.BeginChild("Sidebar", new Vector2(SidebarWidth, height));
		ImGui.BeginGroup();

		// Logo
		if (_logoTexture != null)
		{
			float logoSize = Math.Min(SidebarWidth - 5 * ImGuiHelpers.GlobalScale, 120 * ImGuiHelpers.GlobalScale);
			float logoX = (SidebarWidth - logoSize) / 2 - ImGui.GetStyle().WindowPadding.X;
			ImGui.SetCursorPosX(logoX);
			ImGui.Image(_logoTexture.GetWrapOrEmpty().Handle, new Vector2(logoSize, logoSize));
		}

		ImGui.Spacing();
		ImGui.Spacing();

		// Version
		ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.7f, 1f), "Version");
		ImGui.Text(_version);

		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();

		// Stats
		ImGui.TextColored(new Vector4(0.7f, 0.7f, 0.7f, 1f), "Stats");

		ImGui.Text($"Overlays: {_overlayManager.GetOverlayCount()}");
		ImGui.Text($"Enabled: {_overlayManager.GetEnabledCount()}");
		ImGui.Text($"Visible: {_overlayManager.GetVisibleCount()}");

		bool actRunning = _getActAvailable();
		ImGui.TextColored(
			actRunning ? new Vector4(0.3f, 0.8f, 0.3f, 1f) : new Vector4(0.5f, 0.5f, 0.5f, 1f),
			actRunning ? "ACT: Running" : "ACT: Not found");

		ImGui.EndGroup();
		ImGui.EndChild();
	}

	private void RenderTabBar()
	{
		if (ImGui.BeginTabBar("MainTabs"))
		{
			if (ImGui.BeginTabItem("Settings"))
			{
				if (_currentTab != MainTab.Settings)
				{
					_overlayTab.CloseEditors();
				}

				_currentTab = MainTab.Settings;
				ImGui.EndTabItem();
			}

			ImGuiTabItemFlags flags = _selectOverlaysTab ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;
			_selectOverlaysTab = false;
			if (ImGui.BeginTabItem("Overlays", flags))
			{
				_currentTab = MainTab.Overlays;
				ImGui.EndTabItem();
			}

			ImGui.EndTabBar();
		}
	}

	private void RenderTabContent()
	{
		ImGui.BeginChild("TabContent", Vector2.Zero, true);
		ImGui.BeginGroup();

		switch (_currentTab)
		{
			case MainTab.Settings:
				_generalTab.Draw();
				break;
			case MainTab.Overlays:
				_overlayTab.Draw();
				break;
		}

		ImGui.EndGroup();
		ImGui.EndChild();
	}

	private void RenderBottomBar(bool dirty)
	{
		ImGuiHelpers.ScaledDummy(5);
		ImGui.Separator();
		ImGuiHelpers.ScaledDummy(5);

		float buttonWidth = 80 * ImGuiHelpers.GlobalScale;

		if (!dirty)
		{
			ImGui.BeginDisabled();
		}

		if (ImGui.Button("Save", new Vector2(buttonWidth, 0)))
		{
			SaveAndApply();
		}

		ImGui.SameLine();
		if (ImGui.Button("Revert", new Vector2(buttonWidth, 0)))
		{
			RevertChanges();
		}

		if (!dirty)
		{
			ImGui.EndDisabled();
		}
	}

	private bool IsDirty()
	{
		return _generalTab.IsDirty() || _overlayTab.IsDirty();
	}

	private void SaveAndApply()
	{
		_generalTab.ApplyChanges();
		_overlayTab.ApplyChanges();

		// Save configuration to disk
		_services.PluginInterface.SavePluginConfig(_config);

		// Reload all overlays
		_overlayManager.ReloadAllFromConfig(_config, _getActAvailable());

		Saved?.Invoke();
	}

	private void RevertChanges()
	{
		_generalTab.RevertChanges();
		_overlayTab.RevertChanges();
	}

	/// <summary>
	/// Called when ACT availability changes. Triggers a reload of overlays.
	/// </summary>
	public void OnActAvailabilityChanged()
	{
		_overlayManager.ReloadAllFromConfig(_config, _getActAvailable());
	}

	/// <summary>
	/// Called when an overlay config changes externally (e.g., via command).
	/// </summary>
	public void OnConfigChanged(OverlayConfiguration overlay)
	{
		_overlayTab.RefreshEditState(overlay);
	}
}