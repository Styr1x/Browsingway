namespace Browsingway.Services;

/// <summary>
/// Loads the settings and updates them if they are from an older version.
/// </summary>
internal static class ConfigurationLoader
{
	public static Configuration Load(ServiceContainer services)
	{
		Configuration config = services.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

		// New users start with version 0 as well, but without any overlays
		if (config is { Version: 0, Inlays.Count: > 0 })
		{
			BackUp(services);
			config.IsUpdateNoticePending = true;
		}

		if (config.Migrate())
		{
			services.PluginInterface.SavePluginConfig(config);
			services.PluginLog.Info("Migrated configuration from legacy format");
		}

		return config;
	}

	/// <summary>
	/// Gets the copy of the settings of 1.x, it may not exist.
	/// </summary>
	public static FileInfo GetBackup(ServiceContainer services)
	{
		return new FileInfo(Path.ChangeExtension(services.PluginInterface.ConfigFile.FullName, ".1.x.json"));
	}

	private static void BackUp(ServiceContainer services)
	{
		try
		{
			// An existing one is from before the user went back to 1.x, so it is outdated
			services.PluginInterface.ConfigFile.CopyTo(GetBackup(services).FullName, true);
		}
		catch (Exception e) when (e is IOException or UnauthorizedAccessException)
		{
			services.PluginLog.Error(e, "Could not back up the settings of 1.x");
		}
	}
}
