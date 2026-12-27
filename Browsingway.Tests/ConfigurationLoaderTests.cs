using Browsingway.DevSupport;
using Browsingway.Services;
using Browsingway.UI.Windows;
using Newtonsoft.Json;

namespace Browsingway.Tests;

public sealed class ConfigurationLoaderTests : IDisposable
{
	private const string OldConfig =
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

		Configuration config = Load(OldConfig);

		Assert.Equal(OldConfig, File.ReadAllText(BackupFile));
		Assert.True(config.IsUpdateNoticePending);
		Assert.Equal(1, _saved);
		OverlayConfiguration overlay = Assert.Single(config.Overlays);
		Assert.Equal(("DPS", "DPS", 90f, true), (overlay.Name, overlay.StorageName, overlay.Opacity, overlay.ClickThrough));
		Assert.Equal(2, overlay.VisibilityRules.Count);
	}

	[Fact]
	public void TheNoticeIsShownUntilItIsClosed()
	{
		Configuration config = Load(OldConfig);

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

		Configuration config = Load(OldConfig);

		Assert.Single(config.Overlays);
		Assert.True(config.IsUpdateNoticePending);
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
}
