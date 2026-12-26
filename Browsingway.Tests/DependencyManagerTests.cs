using Browsingway.DevSupport;
using Browsingway.Services;

namespace Browsingway.Tests;

public sealed class DependencyManagerTests : IDisposable
{
	private const string CurrentVersion = "143.0.9+ge88e818+chromium-143.0.7499.40";

	private readonly DirectoryInfo _configDir = Directory.CreateTempSubdirectory("BrowsingwayTests");

	public void Dispose() => _configDir.Delete(true);

	[Theory]
	[InlineData(CurrentVersion, true)]
	[InlineData("1.0", false)]
	[InlineData(null, false)]
	public void LooksForDependenciesInTheConfigDirectory(string? installedVersion, bool expectedReady)
	{
		if (installedVersion != null)
		{
			DirectoryInfo cefDir = _configDir.CreateSubdirectory(Path.Combine("dependencies", "cef"));
			File.WriteAllText(Path.Combine(cefDir.FullName, "VERSION"), installedVersion);
		}

		string pluginDir = Path.Combine(_configDir.FullName, "plugin", "2.0");
		using DependencyManager manager = new(new FakeDalamud().Services, pluginDir, _configDir.FullName);
		bool ready = false;
		manager.DependenciesReady += (_, _) => ready = true;

		manager.Initialise();

		Assert.Equal(expectedReady, ready);
		Assert.Equal(expectedReady ? DependencyManager.ViewMode.Hidden : DependencyManager.ViewMode.Confirm, manager.State);
	}
}
