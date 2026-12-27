using Browsingway.Demo;
using Browsingway.DevSupport;
using Dalamud.Plugin;

namespace Browsingway.DevHost;

/// <summary>
/// Loads and unloads the plugins like Dalamud does it.
/// </summary>
internal sealed class PluginHost(FakeDalamud dalamud) : IDisposable
{
	private const string _demoName = "Browsingway.Demo";

	private Plugin? _browsingway;
	private DemoPlugin? _demo;

	/// <summary>Whether Browsingway should be loaded, happens with the next <see cref="Update"/>.</summary>
	public bool IsBrowsingwayEnabled { get; set; } = true;

	/// <summary>Whether the demo should be loaded, happens with the next <see cref="Update"/>.</summary>
	public bool IsDemoEnabled { get; set; } = true;

	/// <summary>
	/// Must not be called while ImGui draws, the frame still needs the textures.
	/// </summary>
	public void Update()
	{
		if (IsBrowsingwayEnabled != (_browsingway != null))
		{
			_browsingway?.Dispose();
			_browsingway = IsBrowsingwayEnabled ? new Plugin(dalamud.Services.PluginInterface) : null;
		}

		if (IsDemoEnabled != (_demo != null))
		{
			if (_demo != null)
			{
				_demo.Dispose();
				_demo = null;
				dalamud.ReportPluginChange(PluginListInvalidationKind.Unloaded, _demoName);
			}
			else
			{
				_demo = new DemoPlugin(dalamud.CreatePluginInterface(_demoName, "Browsingway Demo", DevPaths.DemoDir), dalamud.Services.Framework,
					dalamud.Services.PluginLog, dalamud.Services.CommandManager);
				dalamud.ReportPluginChange(PluginListInvalidationKind.Loaded, _demoName);
			}
		}
	}

	public void Dispose()
	{
		IsBrowsingwayEnabled = false;
		IsDemoEnabled = false;
		Update();
	}
}