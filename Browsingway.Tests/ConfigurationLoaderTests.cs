using Browsingway.Dev.Support;
using Browsingway.Services;
using Browsingway.UI.Windows;
using Newtonsoft.Json;

namespace Browsingway.Tests;

public sealed class ConfigurationLoaderTests : IDisposable
{
	private const string _oldConfig =
		"""
		{
		  "$type": "Browsingway.Configuration, Browsingway",
		  "Inlays": [
		    {
		      "$type": "Browsingway.InlayConfiguration, Browsingway",
		      "ActOptimizations": true, "ClickThrough": true, "CustomCss": "", "Disabled": false, "Framerate": 60, "Fullscreen": false,
		      "Guid": "47a06814-32c2-474b-9b4d-ff9c14d94ed8", "Hidden": false, "HideInPvP": false, "HideOutOfCombat": true, "HideDelay": 5,
		      "Locked": false, "Muted": false, "Name": "DPS", "Opacity": 90.0, "TypeThrough": false, "Url": "https://example.com", "Zoom": 115.0
		    }
		  ],
		  "Version": 0
		}
		""";

	private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("BrowsingwayTests");
	private readonly FakeDalamud _dalamud;
	private int _saved;

	public ConfigurationLoaderTests()
	{
		_dalamud = new FakeDalamud { ConfigDirectory = _directory.FullName };
		_dalamud.ConfigSaved += () => _saved++;
	}

	public void Dispose() => _directory.Delete(true);

	[Fact]
	public void SettingsOfTheOldVersionAreBackedUp()
	{
		File.WriteAllText(BackupFile, "from an earlier try");

		Configuration config = Load(_oldConfig);

		Assert.Equal(_oldConfig, File.ReadAllText(BackupFile));
		Assert.True(config.IsUpdateNoticePending);
		Assert.Equal(1, _saved);
		OverlayConfiguration overlay = Assert.Single(config.Overlays);
		Assert.Equal(("DPS", "DPS", 90f, true), (overlay.Name, overlay.StorageName, overlay.Opacity, overlay.ClickThrough));
		Assert.Equal(2, overlay.VisibilityRules.Count);
	}

	[Fact]
	public void TheNoticeIsShownUntilItIsClosed()
	{
		Configuration config = Load(_oldConfig);

		// The game was closed too early
		config = Load(JsonConvert.SerializeObject(config));
		UpdateWindow window = CreateWindow(config);
		Assert.True(window.IsOpen);

		window.OnClose();
		Assert.Equal(2, _saved);
		Assert.False(CreateWindow(Load(JsonConvert.SerializeObject(config))).IsOpen);
	}

	[Theory]
	[InlineData(null)] // new user
	[InlineData("""{ "Version": 0, "Inlays": [] }""")]
	[InlineData("""{ "Version": 1, "Overlays": [{ "Name": "DPS" }] }""")]
	public void NobodyElseGetsTheNotice(string? json)
	{
		Configuration config = Load(json);

		Assert.False(CreateWindow(config).IsOpen);
		Assert.False(File.Exists(BackupFile));
	}

	[Fact]
	public void AFailedBackupDoesntStopTheUpdate()
	{
		Directory.CreateDirectory(BackupFile); // can't be overwritten

		Configuration config = Load(_oldConfig);

		Assert.Single(config.Overlays);
		Assert.True(config.IsUpdateNoticePending);
	}

	/// <summary>
	/// Never change these names after the release, existing settings can't be loaded anymore.
	/// </summary>
	[Fact]
	public void EnumsAreStoredWithTheirNames()
	{
		Assert.Equal(["CEF"], GetStoredNames<RenderingBackend>());
		Assert.Equal(["Auto", "SharedMemory", "SharedTexture"], GetStoredNames<FrameTransportSetting>());
		Assert.Equal(["ActAvailable", "InCombat", "InDuty", "InPvp", "LoggedIn"], GetStoredNames<VisibilityTrigger>());
		Assert.Equal(["Disable", "Enable", "Hide", "Show"], GetStoredNames<VisibilityAction>());
		Assert.Equal(["Disabled", "Hidden", "Visible"], GetStoredNames<BaseVisibility>());
		Assert.Equal(["BottomCenter", "BottomLeft", "BottomRight", "Center", "CenterLeft", "CenterRight", "Fullscreen", "System", "Top", "TopLeft", "TopRight"],
			GetStoredNames<ScreenPositionMode>());
	}

	/// <summary>
	/// Development versions of 2.0 stored numbers.
	/// </summary>
	[Fact]
	public void NumbersCanStillBeLoaded()
	{
		Configuration config = Load("""
			{ "Version": 1, "Overlays": [{ "BaseVisibility": 2, "PositionMode": 10, "VisibilityRules": [{ "Trigger": 1, "Action": 3 }] }] }
			""");

		OverlayConfiguration overlay = Assert.Single(config.Overlays);
		VisibilityRule rule = Assert.Single(overlay.VisibilityRules);
		Assert.Equal((BaseVisibility.Disabled, ScreenPositionMode.BottomRight), (overlay.BaseVisibility, overlay.PositionMode));
		Assert.Equal((VisibilityTrigger.InCombat, VisibilityAction.Show), (rule.Trigger, rule.Action));
	}

	private string BackupFile => Path.Combine(_directory.FullName, "Browsingway.1.x.json");

	private Configuration Load(string? json)
	{
		if (json != null) File.WriteAllText(Path.Combine(_directory.FullName, "Browsingway.json"), json);
		_dalamud.SavedConfig = json != null ? JsonConvert.DeserializeObject<Configuration>(json) : null;
		return ConfigurationLoader.Load(_dalamud.Services);
	}

	private UpdateWindow CreateWindow(Configuration config)
	{
		return new UpdateWindow(config, ConfigurationLoader.GetBackup(_dalamud.Services), () => _dalamud.Services.PluginInterface.SavePluginConfig(config), () => { }, _ => { });
	}

	private static IEnumerable<string> GetStoredNames<T>() where T : struct, Enum
	{
		return Enum.GetValues<T>().Select(value => JsonConvert.DeserializeObject<string>(JsonConvert.SerializeObject(value))!).Order(StringComparer.Ordinal);
	}
}
