using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.UI;
using Dalamud.Plugin.Services;
using System.Diagnostics;

namespace Browsingway.Services;

internal class RenderProcessManager : IDisposable
{
	public event EventHandler? Crashed;
	public BrowsingwayRpc? Rpc { get; private set; }

	/// <summary>Creates the textures for the frame data of the render process.</summary>
	public TextureFactory Textures { get; }

	private readonly string _cacheDir;
	private readonly FileStream? _cacheLock;
	private readonly DependencyManager _dependencyManager;
	private readonly int _parentPid;
	private readonly int _remoteDebuggingPort;
	private readonly string _pluginDir;
	private readonly ServiceContainer _services;

	private const uint _maxRestarts = 5; // crashes in a row until we give up
	private const int _maxCacheDirs = 16; // more than anyone runs games, ends the search if no directory can be locked at all
	private const int _maxShutdownMilliseconds = 3000; // usually takes 200, Chromium stores its last changes meanwhile
	private const uint _checkDelaySeconds = 1; // how often we check if the process is alive
	private const uint _processOkAfterSeconds = 5; // not a crash in a row anymore if it has run that long

#if DEBUG
	private const int _defaultRemoteDebuggingPort = 9223; // pages can be inspected at http://localhost:9223
#else
	private const int _defaultRemoteDebuggingPort = 0; // off, it would give every local program access to the pages
#endif

	private string _ipcChannelName;
	private string _keepAliveHandleName;
	private DateTime _lastRenderCheck = DateTime.MinValue;
	private uint _restartCount;
	private Process _process;
	private bool _running;
	private bool _restartRequested;
	private bool _waitForDebugger;

	private readonly Lock _endpointsLock = new();
	private readonly HashSet<string> _localEndpoints = [];
	private bool _hasNewEndpoints;

	public RenderProcessManager(
		ServiceContainer services,
		int pid,
		string pluginDir,
		string configDir,
		DependencyManager dependencyManager,
		int remoteDebuggingPort = _defaultRemoteDebuggingPort)
	{
		_services = services;
		_dependencyManager = dependencyManager;
		_pluginDir = pluginDir;
		(_cacheDir, _cacheLock) = ClaimCacheDir(configDir);
		_parentPid = pid;
		_remoteDebuggingPort = remoteDebuggingPort;

		(_ipcChannelName, _keepAliveHandleName) = CreateNames();
		Rpc = new BrowsingwayRpc(_ipcChannelName);

		_process = SetupProcess();
		Textures = new TextureFactory(_services.PluginLog, () => _process.Handle);
	}

	internal Process Process => _process;
	internal string CacheDir => _cacheDir;

	/// <summary>
	/// Every render process gets its own names. With Wine a crashed one can stay around and still use the old ones, and the ID of the game is often the same.
	/// </summary>
	private (string IpcChannel, string KeepAliveHandle) CreateNames()
	{
		string id = $"{_parentPid}-{Guid.NewGuid():N}";
		return ($"BrowsingwayRendererIpcChannel{id}", $"BrowsingwayRendererKeepAlive{id}");
	}

	/// <summary>
	/// Every running game needs its own cache, Chromium can't share it. The first one gets the normal directory.
	/// The lock belongs to the game process, so Windows releases it in any case.
	/// </summary>
	private (string Directory, FileStream? Lock) ClaimCacheDir(string configDir)
	{
		string firstDir = Path.Combine(configDir, "cef-cache");
		for (int i = 1; i <= _maxCacheDirs; i++)
		{
			string directory = i == 1 ? firstDir : $"{firstDir}-{i}";
			try
			{
				return (directory, new FileStream($"{directory}.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None));
			}
			catch (IOException)
			{
				_services.PluginLog.Info($"{directory} is used by another game.");
			}
			catch (UnauthorizedAccessException e)
			{
				_services.PluginLog.Warning(e, "Could not lock the browser cache, only one game can use it.");
				break;
			}
		}

		return (firstDir, null);
	}

	public void Dispose()
	{
		Stop();

		_process.Dispose();
		Rpc?.Dispose();
		_cacheLock?.Dispose();
	}

	public void Start()
	{
		if (_running)
		{
			return;
		}

		Launch(_process);

		_running = true;
	}

	/// <summary>
	/// Sets the local programs that pages may connect to. Chromium only accepts them at the start, so new ones restart a running render process.
	/// Endpoints that aren't needed anymore stay until the plugin is loaded again.
	/// </summary>
	public void AddLocalEndpoints(IEnumerable<string> endpoints)
	{
		lock (_endpointsLock)
		{
			string[] newEndpoints = [.. endpoints.Except(_localEndpoints)];
			_localEndpoints.UnionWith(newEndpoints);
			if (newEndpoints.Length == 0 || !_running) return;

			_services.PluginLog.Info($"An overlay connects to another local program: {string.Join(", ", newEndpoints)}");

			// Already on its way otherwise
			if (_hasNewEndpoints) return;
			_hasNewEndpoints = true;
		}

		Restart(false);
	}

	private void Launch(Process process)
	{
		lock (_endpointsLock)
		{
			process.StartInfo.Arguments = CreateArguments();
			_hasNewEndpoints = false;
			process.Start();
		}

		process.BeginOutputReadLine();
		process.BeginErrorReadLine();
	}

	private int _restarting = 0; // This needs to be a numeric type for Interlocked.Exchange

	public void EnsureRenderProcessIsAlive()
	{
		if (!_running)
		{
			return;
		}

		// only check every second, reduces stress on the render thread
		if (DateTime.Now - _lastRenderCheck < TimeSpan.FromSeconds(_checkDelaySeconds))
		{
			return;
		}

		_lastRenderCheck = DateTime.Now;

		if (!HasProcessExited())
		{
			// process is still running, reset restart counter if it ran for at least 5 seconds
			if (_restartCount > 0 && DateTime.Now - _process.StartTime > TimeSpan.FromSeconds(_processOkAfterSeconds))
			{
				_restartCount = 0;
			}

			return;
		}

		if (_restartCount >= _maxRestarts)
		{
			_services.PluginLog.Error("Render process is crashing in a loop - please check the logs. No further restarts will be attempted until Browsingway is restarted.");
			Stop();
			Rpc?.Dispose();
			Rpc = null;
			OnProcessCrashed();
			return;
		}

		Task.Run(() =>
		{
			if (_hasExited && 0 == Interlocked.Exchange(ref _restarting, 1))
			{
				try
				{
					if (_restartRequested)
					{
						_services.PluginLog.Info("Restarting render process.");
					}
					else
					{
						// process crashed, restart
						_restartCount++;
						_services.PluginLog.Error($"Render process crashed - will restart asap (attempt {_restartCount}/{_maxRestarts}).");
					}

					(_ipcChannelName, _keepAliveHandleName) = CreateNames();
					Rpc?.Reconnect(_ipcChannelName);
					if (!_running) return; // the plugin was unloaded meanwhile

					_process = SetupProcess();
					_restartRequested = false;
					Launch(_process);
					_waitForDebugger = false;

					// notify everyone that we have to reinit
					OnProcessCrashed();

					// reset the process exit flag
					_hasExited = false;
				}
				catch (Exception e)
				{
					_services.PluginLog.Error(e, "Failed to restart render process");
				}
				finally
				{
					Interlocked.Exchange(ref _restarting, 0);
				}
			}
		});
	}

	public void Stop()
	{
		if (!_running) { return; }

		_running = false;
		ShutDownProcess(_process, _keepAliveHandleName);
	}

	/// <summary>
	/// Restarts the render process. The new one gets started by <see cref="EnsureRenderProcessIsAlive"/>.
	/// </summary>
	/// <param name="waitForDebugger">Hold the new process until a debugger is attached. Debug builds only.</param>
	/// <returns>False if the render process is not running.</returns>
	public bool Restart(bool waitForDebugger)
	{
		if (!_running) { return false; }

		_waitForDebugger = waitForDebugger;
		_restartRequested = true;

		Process process = _process;
		string keepAliveHandleName = _keepAliveHandleName;
		Task.Run(() => ShutDownProcess(process, keepAliveHandleName));
		return true;
	}

	private static void ShutDownProcess(Process process, string keepAliveHandleName)
	{
		// Grab the handle the process is waiting on and open it up
		EventWaitHandle handle = new(false, EventResetMode.ManualReset, keepAliveHandleName);
		handle.Set();
		handle.Dispose();

		// Give the process some time to gracefully shut down, then kill it
		try
		{
			process.WaitForExit(_maxShutdownMilliseconds);
			process.Kill();
		}
		catch (InvalidOperationException)
		{
			// Never started because the last restart has failed
		}
	}

	private bool _hasExited = false;
	private int _checkingExited = 0; // This needs to be a numeric type for Interlocked.Exchange

	private bool HasProcessExited()
	{
		// Process.HasExited can be an expensive call (on some systems?), so it's
		// offloaded to a Task, here. This could be related to Riot's Vanguard
		// kernel anti-cheat. The performance bottleneck occurs in ntdll, so this
		// is difficult to isolate and debug.
		Task.Run(() =>
		{
			if (!_hasExited && 0 == Interlocked.Exchange(ref _checkingExited, 1))
			{
				try
				{
					_hasExited = _process.HasExited;
				}
				catch (Exception e)
				{
					_services.PluginLog.Error(e, "Failed to get process exit status");
				}
				finally
				{
					Interlocked.Exchange(ref _checkingExited, 0);
				}
			}
		});

		return _hasExited;
	}

	private string CreateArguments()
	{
		string cefAssemblyDir = _dependencyManager.GetDependencyPathFor("cef");

		RenderParams processArgs = new()
		{
			ParentPid = _parentPid,
			DalamudAssemblyDir = Path.GetDirectoryName(typeof(IPluginLog).Assembly.Location)!,
			CefAssemblyDir = cefAssemblyDir,
			CefCacheDir = _cacheDir,
			DxgiAdapterLuidLow = DxHandler.AdapterLuid.LowPart,
			DxgiAdapterLuidHigh = DxHandler.AdapterLuid.HighPart,
			KeepAliveHandleName = _keepAliveHandleName,
			IpcChannelName = _ipcChannelName,
			RemoteDebuggingPort = _remoteDebuggingPort,
			WaitForDebugger = _waitForDebugger,
			LocalEndpoints = [.. _localEndpoints]
		};

		return RenderParamsSerializer.Serialize(processArgs);
	}

	private Process SetupProcess()
	{
		Process process = new();
		process.StartInfo = new ProcessStartInfo
		{
			FileName = Path.Combine(_pluginDir, "renderer", "Browsingway.Renderer.exe"),
			UseShellExecute = false,
			CreateNoWindow = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true
		};

		process.OutputDataReceived += (_, args) =>
		{
			if ( args.Data?.Length > 0 )
				_services.PluginLog.Info($"[Render]: {args.Data}");
		};
		process.ErrorDataReceived += (_, args) =>
		{
			if ( args.Data?.Length > 0 )
				_services.PluginLog.Error($"[Render]: {args.Data}");
		};

		return process;
	}

	private void OnProcessCrashed()
	{
		Crashed?.Invoke(this, EventArgs.Empty);
	}
}