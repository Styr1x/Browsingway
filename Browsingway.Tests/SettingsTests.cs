using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Browsingway.UI.Windows;
using Browsingway.UI.Windows.SettingsTabs;

namespace Browsingway.Tests;

public class SettingsTests
{
	private readonly Configuration _config = new()
	{
		Version = 1,
		Overlays = { new OverlayConfiguration { Name = "A", Url = "https://a" }, new OverlayConfiguration { Name = "B", Url = "https://b" } }
	};

	private readonly OverlaySettingsTab _tab;

	public SettingsTests()
	{
		_tab = new OverlaySettingsTab(_config, null!, () => false, null);
	}

	[Fact]
	public void NothingIsDirtyAtTheStart()
	{
		Assert.False(_tab.IsDirty());
		Assert.False(new GeneralSettingsTab(_config, new PluginPermissions(_config, () => { }), _ => true).IsDirty());
	}

	[Fact]
	public void EditsDontTouchTheConfigBeforeSaving()
	{
		_tab.EditStates[0].Name = "changed";

		Assert.True(_tab.IsDirty());
		Assert.Equal("A", _config.Overlays[0].Name);
	}

	[Fact]
	public void SavingAfterRevertUpdatesTheLiveObjects()
	{
		// Overlay windows hold references to these objects
		OverlayConfiguration live = _config.Overlays[0];

		_tab.EditStates[0].Name = "discarded";
		_tab.RevertChanges();
		Assert.False(_tab.IsDirty());

		_tab.EditStates[0].Name = "saved";
		_tab.ApplyChanges();

		Assert.False(_tab.IsDirty());
		Assert.Same(live, _config.Overlays[0]);
		Assert.Equal("saved", live.Name);
	}

	[Fact]
	public void RenamedOverlaysKeepTheirStorage()
	{
		string storage = _config.Overlays[0].StorageName;

		_tab.EditStates[0].Name = "renamed";
		_tab.ApplyChanges();

		Assert.Equal("renamed", _config.Overlays[0].Name);
		Assert.Equal(storage, _config.Overlays[0].StorageName);
		Assert.NotEqual(storage, _config.Overlays[1].StorageName);
	}

	[Fact]
	public void DeletedOverlaysCanBeSaved()
	{
		_tab.EditStates.RemoveAt(1);
		Assert.True(_tab.IsDirty());
		Assert.Equal(2, _config.Overlays.Count);

		_tab.ApplyChanges();

		Assert.False(_tab.IsDirty());
		Assert.Equal("A", Assert.Single(_config.Overlays).Name);
	}

	[Fact]
	public void DeletedOverlaysCanBeReverted()
	{
		_tab.EditStates.RemoveAt(1);
		_tab.RevertChanges();

		Assert.False(_tab.IsDirty());
		Assert.Equal(2, _tab.EditStates.Count);
	}

	[Fact]
	public void UntouchedNewOverlaysCanBeSaved()
	{
		OverlayEditState added = OverlayEditState.FromConfig(new OverlayConfiguration());
		_tab.EditStates.Add(added);
		Assert.True(_tab.IsDirty());

		_tab.ApplyChanges();

		Assert.False(_tab.IsDirty());
		Assert.Equal(added.Guid, _config.Overlays[2].Guid);
	}

	[Fact]
	public void CommandsOnlyRefreshTheirOwnOverlay()
	{
		_tab.EditStates[0].Url = "https://pending-a";
		_tab.EditStates[1].Url = "https://pending-b";
		_config.Overlays[0].Locked = true;

		_tab.RefreshEditState(_config.Overlays[0]);

		Assert.True(_tab.EditStates[0].Locked);
		Assert.Equal("https://a", _tab.EditStates[0].Url);
		Assert.Equal("https://pending-b", _tab.EditStates[1].Url);
	}

	[Fact]
	public void BrowserIsCautiousByDefault()
	{
		// Links from strangers need an explicit decision
		Assert.False(new Configuration().OpenLinksFromChat);
	}

	[Fact]
	public void AllowedSitesCanBeSavedAndReverted()
	{
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true);

		general._onlyAllowedSites = true;
		general._allowedSites.Add("discarded.com");
		Assert.True(general.IsDirty());
		general.RevertChanges();
		Assert.False(general.IsDirty());
		Assert.Empty(general._allowedSites);

		general._onlyAllowedSites = true;
		general._allowedSites.Add("example.com");
		Assert.Empty(_config.AllowedSites);
		general.ApplyChanges();

		Assert.False(general.IsDirty());
		Assert.True(_config.OnlyAllowedSites);
		Assert.Equal(["example.com"], _config.AllowedSites);
	}

	[Fact]
	public void SitesAllowedInTheBrowserKeepPendingEdits()
	{
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true);
		AllowedSites sites = new(_config, () => { });
		sites.SiteAdded += general.OnSiteAllowed;
		general._allowedSites.Add("pending.com");

		sites.Allow("example.com");
		general.ApplyChanges();

		Assert.Equal(["pending.com", "example.com"], _config.AllowedSites);
	}

	[Fact]
	public void GeneralSettingsCanBeSavedAndReverted()
	{
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true);

		general._browserStartPage = "https://discarded";
		Assert.True(general.IsDirty());
		general.RevertChanges();
		Assert.False(general.IsDirty());

		general._browserStartPage = "https://saved";
		Assert.Equal("about:blank", _config.BrowserStartPage);
		general.ApplyChanges();

		Assert.False(general.IsDirty());
		Assert.Equal("https://saved", _config.BrowserStartPage);
	}

	[Fact]
	public void PluginPermissionsAreOnlyChangedOnSave()
	{
		PluginPermissions permissions = new(_config, () => { });
		GeneralSettingsTab tab = new(_config, permissions, _ => true);
		permissions.Changed += tab.OnPermissionChanged;
		permissions.Set(new CallingPlugin("A", "Plugin A"), true);
		List<string> changes = [];
		permissions.Changed += changes.Add;
		Assert.False(tab.IsDirty());

		// The question of another plugin is answered in the meantime
		tab._pluginPermissions["A"] = false;
		permissions.Set(new CallingPlugin("B", "Plugin B"), true);
		Assert.True(tab.IsDirty());
		Assert.Equal(PermissionState.Granted, permissions.Get("A"));

		tab.ApplyChanges();
		Assert.False(tab.IsDirty());
		Assert.Equal(["B", "A"], changes);
		Assert.Equal((PermissionState.Denied, PermissionState.Granted), (permissions.Get("A"), permissions.Get("B")));
		Assert.Equal("Plugin A", _config.PluginPermissions[0].Name);
	}

	[Fact]
	public void RemovedPluginPermissionsAreForgottenOnSave()
	{
		PluginPermissions permissions = new(_config, () => { });
		GeneralSettingsTab tab = new(_config, permissions, _ => true);
		permissions.Changed += tab.OnPermissionChanged;
		permissions.Set(new CallingPlugin("A", "Plugin A"), true);
		permissions.Set(new CallingPlugin("B", "Plugin B"), true);

		tab._pluginPermissions.Remove("A");
		Assert.True(tab.IsDirty());
		Assert.Equal(PermissionState.Granted, permissions.Get("A"));

		tab.RevertChanges();
		Assert.False(tab.IsDirty());

		tab._pluginPermissions.Remove("A");
		tab.ApplyChanges();
		Assert.False(tab.IsDirty());
		Assert.Equal((PermissionState.Undecided, PermissionState.Granted), (permissions.Get("A"), permissions.Get("B")));
		Assert.Equal("B", Assert.Single(_config.PluginPermissions).InternalName);
	}

	[Fact]
	public void SuggestedOverlaysAreOnlyStoredOnSave()
	{
		OverlaySettingsTab tab = new(_config, null!, () => false, null);
		OverlayConfiguration suggestion = new() { Name = "Timers", Url = "https://timers" };

		// Twice the same doesn't add two overlays
		tab.AddSuggestion(suggestion, "Plugin");
		tab.AddSuggestion(new OverlayConfiguration { Name = "Timers", Url = "https://timers/new" }, "Plugin");
		Assert.True(tab.IsDirty());
		Assert.Equal(2, _config.Overlays.Count);
		Assert.Equal(3, tab.EditStates.Count);

		tab.RevertChanges();
		Assert.False(tab.IsDirty());

		tab.AddSuggestion(suggestion, "Plugin");
		tab.ApplyChanges();
		Assert.Equal("https://timers", _config.Overlays[2].Url);

		// Belongs to the user now
		tab.EditStates[2].Url = "https://mine";
		tab.ApplyChanges();
		tab.AddSuggestion(new OverlayConfiguration { Name = "Timers", Url = "https://timers" }, "Plugin");
		tab.ApplyChanges();
		Assert.Equal(["https://mine", "https://timers"], _config.Overlays.Skip(2).Select(o => o.Url));
	}
}