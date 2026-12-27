using Browsingway.Commands;
using Browsingway.Common.Ipc;
using Browsingway.Interop;
using Browsingway.Services;
using Browsingway.Services.Pages;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using System.Numerics;
using System.Reflection;

namespace Browsingway;

public class Plugin : IDalamudPlugin
{
	private const string _command = "/bw";

	private readonly DependencyManager _dependencyManager;
	private readonly string _pluginConfigDir;
	private readonly string _pluginDir;
	private readonly ServiceContainer _services;
	private readonly ActManager _actManager;

	private RenderProcessManager? _renderProcess;
	private OverlayManager? _overlayManager;
	private GameEnvTracker? _visibilityTracker;
	private SettingsWindow? _settingsWindow;
	private DependencyWindow? _dependencyWindow;
	private BrowserWindow? _browserWindow;
	private OverlayCommandHandler? _commandHandler;
	private ChatLinkHandler? _chatLinkHandler;
	private WebPageManager? _webPages;
	private PermissionWindow? _permissionWindow;
	private IpcService? _ipcService;
	private Configuration? _config;
	private readonly WindowSystem _windowSystem = new("Browsingway");

	public Plugin(IDalamudPluginInterface pluginInterface)
	{
		// Initialize service container via Dalamud IoC
		_services = pluginInterface.Create<ServiceContainer>()!;

		_pluginDir = pluginInterface.AssemblyLocation.DirectoryName ?? "";
		if (string.IsNullOrEmpty(_pluginDir))
		{
			throw new Exception("Could not determine plugin directory");
		}

		_pluginConfigDir = pluginInterface.GetPluginConfigDirectory();

		_actManager = new ActManager(_services);

		_dependencyManager = new DependencyManager(_services, _pluginDir, _pluginConfigDir);
		_dependencyManager.DependenciesReady += (_, _) => DependenciesReady();
		// Initialise DependencyWindow
		_dependencyWindow = new DependencyWindow(_dependencyManager, _services, _pluginDir);
		_windowSystem.AddWindow(_dependencyWindow);
		
		_dependencyManager.Initialise();

		// Hook up render hook
		pluginInterface.UiBuilder.Draw += Render;
	}

	// Required for LivePluginLoader support
	public string AssemblyLocation { get; } = Assembly.GetExecutingAssembly().Location;
	public string Name => "Browsingway";

	public void Dispose()
	{
		_services.PluginInterface.UiBuilder.Draw -= Render;
		WndProcHandler.WndProcMessage -= OnWndProc;

		_ipcService?.Dispose();
		_permissionWindow?.Dispose();
		_chatLinkHandler?.Dispose();
		_visibilityTracker?.Dispose();
		_webPages?.Dispose();
		_overlayManager?.Dispose();
		_renderProcess?.Dispose();
		_settingsWindow?.Dispose();
		_browserWindow?.Dispose();
		_dependencyWindow?.Dispose();

		_windowSystem.RemoveAllWindows();

		_services.CommandManager.RemoveHandler(_command);

		WndProcHandler.Shutdown();
		DxHandler.Shutdown();

		_dependencyManager.Dispose();
	}

	private void DependenciesReady()
	{
		// Spin up DX handling from the plugin interface
		DxHandler.Initialise(_services.PluginInterface);

		// Spin up WndProc hook
		WndProcHandler.Initialise(DxHandler.WindowHandle);
		WndProcHandler.WndProcMessage += OnWndProc;

		// Boot the render process
		int pid = Environment.ProcessId;
		_renderProcess = new RenderProcessManager(_services, pid, _pluginDir, _pluginConfigDir, _dependencyManager);

		// Create visibility tracker
		_visibilityTracker = new GameEnvTracker(_services, _actManager);

		// Load configuration
		_config = _services.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();

		// Migrate legacy configuration if needed
		if (_config.Migrate())
		{
			_services.PluginInterface.SavePluginConfig(_config);
			_services.PluginLog.Info("Migrated configuration from legacy format");
		}

		AllowedSites allowedSites = new(_config, () => _services.PluginInterface.SavePluginConfig(_config));

		// Create overlay manager
		_overlayManager = new OverlayManager(_services, _renderProcess, _pluginDir, _windowSystem, _visibilityTracker, allowedSites);
		PluginPermissions permissions = new(_config, () => _services.PluginInterface.SavePluginConfig(_config));
		_webPages = new WebPageManager(_services, _renderProcess, _overlayManager, _windowSystem, _pluginDir,
			plugin => permissions.Get(plugin) == PermissionState.Granted);

		// Create settings window
		_settingsWindow = new SettingsWindow(
			_services,
			_overlayManager,
			_config,
			() => _actManager.IsRunning,
			_pluginDir,
			allowedSites,
			permissions);

		_windowSystem.AddWindow(_settingsWindow);

		_permissionWindow = new PermissionWindow(permissions);
		_windowSystem.AddWindow(_permissionWindow);

		// Create browser control window
		_browserWindow = new BrowserWindow(
			_services,
			_overlayManager,
			_renderProcess,
			_config,
			_pluginDir,
			allowedSites);

		_windowSystem.AddWindow(_browserWindow);
		_settingsWindow.OpenInBrowserRequested += _browserWindow.OpenOverlay;

		_chatLinkHandler = new ChatLinkHandler(_services, _config, _browserWindow.OpenUrl);

		// Create command handler
		_commandHandler = new OverlayCommandHandler(
			_services,
			_overlayManager,
			() => _config!,
			overlay =>
			{
				_services.PluginInterface.SavePluginConfig(_config!);
				_overlayManager.ReloadAllFromConfig(_config!, _actManager.IsRunning);
				_settingsWindow.OnConfigChanged(overlay);
			});

		// Handle renderer ready event
		_renderProcess.Rpc!.RendererReady += OnRendererReady;

		_renderProcess.AddLocalEndpoints(LocalEndpoints.Find(_config.Overlays.Select(o => o.Url)));
		_renderProcess.Start();

		// Handle ACT availability changes
		_actManager.AvailabilityChanged += OnActAvailabilityChanged;

		// Hook up the main BW command
		_services.CommandManager.AddHandler(_command,
			new CommandInfo(HandleCommand) { HelpMessage = "Control Browsingway from the chat line! Type '/bw config' or open the settings for more info.", ShowInHelp = true });

		_ipcService = new IpcService(_services, _webPages, permissions, _settingsWindow.SuggestOverlay);
		_services.Framework.RunOnFrameworkThread(_ipcService.Start);
	}

	private void OnRendererReady(RendererReadyMessage msg)
	{
		if (!msg.HasDxSharedTexturesSupport)
		{
			_services.PluginLog.Error("Could not initialize shared textures transport. Browsingway will not work.");
			return;
		}

		_services.Framework.RunOnFrameworkThread(() =>
		{
			// Initial load of overlays from config
			_overlayManager?.ReloadAllFromConfig(_config!, _actManager.IsRunning);

			// Sync all overlay state to renderer (self-healing on reconnect)
			_overlayManager?.SyncNow();
		});
	}

	private WndProcResult OnWndProc(WindowsMessage msg, ulong wParam, long lParam)
	{
		// First check browser window for keyboard events
		var browserResult = _browserWindow?.WndProcMessage(msg, wParam, lParam) ?? WndProcResult.NotHandled;
		if (browserResult.Handled)
			return browserResult;

		var pageResult = _webPages?.HandleWndProc(msg, wParam, lParam) ?? WndProcResult.NotHandled;
		if (pageResult.Handled)
			return pageResult;

		return _overlayManager?.HandleWndProc(msg, wParam, lParam) ?? WndProcResult.NotHandled;
	}

	private void OnActAvailabilityChanged(object? sender, bool e)
	{
		_settingsWindow?.OnActAvailabilityChanged();
	}

	private void Render()
	{
		_renderProcess?.EnsureRenderProcessIsAlive();
		_actManager.Check();

		// Push style before WindowSystem draws overlays
		_windowSystem.Draw();
		
	}

	private void HandleCommand(string command, string rawArgs)
	{
		string[] args = rawArgs.Split(null as char[], 2, StringSplitOptions.RemoveEmptyEntries);

		if (args.Length == 0)
		{
			_services.Chat.PrintError("No subcommand specified. Valid subcommands are: config,browser,overlay.");
			return;
		}

		string subcommandArgs = args.Length > 1 ? args[1] : "";

		switch (args[0])
		{
			case "config":
				_settingsWindow?.Open();
				break;
			case "browser":
				_browserWindow?.Open();
				break;
			case "inlay":
			case "overlay":
				_commandHandler?.Handle(subcommandArgs);
				break;
#if DEBUG
			case "dev":
				HandleDevCommand(subcommandArgs);
				break;
#endif
			default:
				_services.Chat.PrintError($"Unknown subcommand '{args[0]}'. Valid subcommands are: config,browser,overlay,inlay.");
				break;
		}
	}

#if DEBUG
	private void HandleDevCommand(string args)
	{
		if (args is not ("restart" or "restart wait"))
		{
			_services.Chat.PrintError("Unknown dev command. Valid commands are: restart,restart wait.");
			return;
		}

		bool wait = args == "restart wait";
		if (_renderProcess?.Restart(wait) != true)
		{
			_services.Chat.PrintError("The render process is not running.");
			return;
		}

		_services.Chat.Print(wait
			? "Restarting the render process. It waits for a debugger, the process ID is in the log."
			: "Restarting the render process.");
	}
#endif
}
