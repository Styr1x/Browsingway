using BrowsingwayApi;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace Browsingway.SamplePlugin;

/// <summary>
/// Shows what other plugins can do with Browsingway. Every file in "Examples" is about one way to show web content.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
	private const string _command = "/bwsample";

	private readonly IDalamudPluginInterface _pluginInterface;
	private readonly ICommandManager _commands;
	private readonly BrowsingwayClient _client;
	private readonly SampleWindow _window;
	private readonly WindowSystem _windowSystem = new("BrowsingwaySample");

	public Plugin(IDalamudPluginInterface pluginInterface, IFramework framework, IPluginLog log, ICommandManager commands)
	{
		_pluginInterface = pluginInterface;
		_commands = commands;

		// The only thing you need. It doesn't matter whether Browsingway is loaded already.
		_client = new BrowsingwayClient(pluginInterface, framework, log);

		_window = new SampleWindow(_client, Path.Combine(pluginInterface.AssemblyLocation.DirectoryName!, "web"));
		_windowSystem.AddWindow(_window);

		_commands.AddHandler(_command, new CommandInfo((_, _) => _window.Toggle()) { HelpMessage = "Opens the sample of Browsingway." });
		_pluginInterface.UiBuilder.Draw += Draw;
		_pluginInterface.UiBuilder.OpenMainUi += _window.Toggle;
	}

	public void Dispose()
	{
		_pluginInterface.UiBuilder.OpenMainUi -= _window.Toggle;
		_pluginInterface.UiBuilder.Draw -= Draw;
		_commands.RemoveHandler(_command);
		_windowSystem.RemoveAllWindows();

		// Browsingway removes all web contents on its own as soon as the plugin is unloaded
		_client.Dispose();
	}

	private void Draw()
	{
		_windowSystem.Draw();
		_window.DrawOutside();
	}
}