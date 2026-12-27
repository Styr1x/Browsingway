using Browsingway.Dev.Support;
using Dalamud.Plugin;

namespace Browsingway.Dev.Host;

/// <summary>
/// Loads and unloads the plugins like Dalamud does it.
/// </summary>
internal sealed class PluginHost(FakeDalamud dalamud) : IDisposable
{
	private const string _sampleName = "Browsingway.SamplePlugin";

	private Plugin? _browsingway;
	private SamplePlugin.Plugin? _sample;

	/// <summary>Whether Browsingway should be loaded, happens with the next <see cref="Update"/>.</summary>
	public bool IsBrowsingwayEnabled { get; set; } = true;

	/// <summary>Whether the sample should be loaded, happens with the next <see cref="Update"/>.</summary>
	public bool IsSampleEnabled { get; set; } = true;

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

		if (IsSampleEnabled != (_sample != null))
		{
			if (_sample != null)
			{
				_sample.Dispose();
				_sample = null;
				dalamud.ReportPluginChange(PluginListInvalidationKind.Unloaded, _sampleName);
			}
			else
			{
				_sample = new SamplePlugin.Plugin(dalamud.CreatePluginInterface(_sampleName, "Browsingway Sample", DevPaths.SampleDir), dalamud.Services.Framework,
					dalamud.Services.PluginLog, dalamud.Services.CommandManager);
				dalamud.ReportPluginChange(PluginListInvalidationKind.Loaded, _sampleName);
			}
		}
	}

	public void Dispose()
	{
		IsBrowsingwayEnabled = false;
		IsSampleEnabled = false;
		Update();
	}
}