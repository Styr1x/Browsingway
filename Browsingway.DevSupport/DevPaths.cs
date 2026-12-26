using Browsingway.Services;

namespace Browsingway.DevSupport;

public static class DevPaths
{
	/// <summary>Build output of the plugin, contains the renderer.</summary>
	public static string PluginDir { get; } = Path.Combine(FindSolutionDir(), "out");

	/// <summary>
	/// Config directory of the installed plugin. Only used to read the CEF binaries, never write to it.
	/// Can be changed with the environment variable BROWSINGWAY_CONFIG_DIR.
	/// </summary>
	public static string InstalledConfigDir { get; } = Environment.GetEnvironmentVariable("BROWSINGWAY_CONFIG_DIR") ?? Path.Combine(
		Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XIVLauncher", "pluginConfigs", "Browsingway");

	/// <summary>Whether the installed CEF binaries have the version the renderer needs.</summary>
	public static bool IsCefInstalled
	{
		get
		{
			string versionFile = Path.Combine(InstalledConfigDir, "dependencies", "cef", "VERSION");
			return File.Exists(versionFile) && File.ReadAllText(versionFile).Contains(DependencyManager.CefVersion);
		}
	}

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
