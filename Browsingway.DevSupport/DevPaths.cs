namespace Browsingway.DevSupport;

public static class DevPaths
{
	/// <summary>Build output of the plugin, contains the renderer.</summary>
	public static string PluginDir { get; } = Path.Combine(FindSolutionDir(), "out");

	/// <summary>Config directory of the installed plugin. Only used to read the CEF binaries, never write to it.</summary>
	public static string InstalledConfigDir { get; } = Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "pluginConfigs", "Browsingway");

	public static bool IsCefInstalled => File.Exists(Path.Combine(InstalledConfigDir, "dependencies", "cef", "VERSION"));

	private static string FindSolutionDir()
	{
		DirectoryInfo? dir = new(AppContext.BaseDirectory);
		while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Browsingway.sln")))
		{
			dir = dir.Parent;
		}

		return dir?.FullName ?? throw new InvalidOperationException("Has to run from within the repository.");
	}
}
