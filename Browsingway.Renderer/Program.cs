using Browsingway.Common;
using Browsingway.Common.Ipc;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Runtime.CompilerServices;
using TerraFX.Interop.Windows;

namespace Browsingway.Renderer;

internal static class Program
{
	private static string _cefAssemblyDir = null!;
	private static string _dalamudAssemblyDir = null!;

	private static Thread? _parentWatchThread;
	private static EventWaitHandle? _waitHandle;

	private static RendererRpc _rpc = null!;

	private static readonly Dictionary<Guid, WebContent> _webContents = new();
	private static readonly Dictionary<Guid, PluginContent> _pluginContents = new();

	// The only sites browser tabs may open, null for no restriction
	private static volatile string[]? _allowedSites;

	private static bool _hasDevice;
	private static FrameTransport? _transport;
	private static bool _isShuttingDown;
	private static readonly object _lockIpc = new();

	private static void Main(string[] rawArgs)
	{
		Console.WriteLine("Render process running.");

		// Deserialize the arguments
		var args = RenderParamsSerializer.Deserialize(rawArgs[0]);

		// Need to pull these out before Run() so the resolver can access.
		_cefAssemblyDir = args.CefAssemblyDir;
		_dalamudAssemblyDir = args.DalamudAssemblyDir;

		AppDomain.CurrentDomain.AssemblyResolve += CustomAssemblyResolver;

		Run(args);
	}

	// Main process logic. Seperated to ensure assembly resolution is configured.
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void Run(RenderParams args)
	{
		_waitHandle = new EventWaitHandle(false, EventResetMode.ManualReset, args.KeepAliveHandleName);

		// Boot up a thread to make sure we shut down if parent dies
		_parentWatchThread = new Thread(WatchParentStatus);
		_parentWatchThread.Start(args.ParentPid);

#if DEBUG
		if (args.WaitForDebugger)
		{
			Console.WriteLine($"Waiting for a debugger to attach to process {Environment.ProcessId}...");
			while (!Debugger.IsAttached)
			{
				if (_waitHandle.WaitOne(100))
				{
					return; // plugin was unloaded in the meantime
				}
			}
		}
#endif

		AppDomain.CurrentDomain.FirstChanceException += (_, e) => Console.Error.WriteLine(e.Exception.ToString());

		// Without it the frame data goes through shared memory
		_hasDevice = DxHandler.Initialise(new LUID {LowPart = args.DxgiAdapterLuidLow, HighPart = args.DxgiAdapterLuidHigh});
		// Can't be opened anymore with reduced rights
		_rpc = new RendererRpc(args.IpcChannelName);

		ReducedRights.Apply(args.CefCacheDir);
		if (!CefHandler.Initialise(_cefAssemblyDir, args.CefCacheDir, args.ParentPid, args.LocalEndpoints ?? [], args.RemoteDebuggingPort))
		{
			// The plugin starts a new process, until then the other one is hopefully gone
			Console.Error.WriteLine("FATAL: Chromium could not be started. Another render process may still be using the same cache.");
			Environment.Exit(1);
		}

		InitializeIpc();

		Console.WriteLine("Notifying on ready state.");

		// Notify plugin that render process is running
		_ = _rpc.RendererReady(_hasDevice, _hasDevice ? DxHandler.CreateProbeTexture() : IntPtr.Zero);

		Console.WriteLine("Waiting...");

		_waitHandle.WaitOne();
		Console.WriteLine("Render process shutting down.");
		lock (_lockIpc)
		{
			_isShuttingDown = true;
		}

		// Chromium paints until the end, so the device has to be the last one
		foreach (WebContent webContent in _webContents.Values)
		{
			webContent.Dispose();
		}

		CefHandler.Shutdown();
		DxHandler.Shutdown();
	}

	private static void InitializeIpc()
	{
		// Declarative state sync
		_rpc.SyncWebContents += RpcOnSyncWebContents;

		// Imperative actions (user-triggered, not state)
		_rpc.Navigate += RpcOnNavigate;
		_rpc.Debug += RpcOnDebug;
		_rpc.MouseButton += RpcOnMouseButton;
		_rpc.KeyEvent += RpcOnKeyEvent;
		_rpc.GoBack += RpcOnGoBack;
		_rpc.GoForward += RpcOnGoForward;
		_rpc.Reload += RpcOnReload;
		_rpc.PluginContent += RpcOnPluginContent;
		_rpc.ExecuteJs += RpcOnExecuteJs;
		_rpc.InsertText += RpcOnInsertText;
	}

	#region Declarative State Sync

	private static void RpcOnSyncWebContents(SyncWebContentsMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			_allowedSites = msg.RestrictSites ? [.. msg.AllowedSites ?? []] : null;
			FrameTransport transport = _hasDevice ? msg.Transport : FrameTransport.SharedMemory;
			if (transport != _transport)
			{
				_transport = transport;
				Console.WriteLine(transport == FrameTransport.SharedMemory
					? $"Sending frame data through shared memory{(_hasDevice ? "" : ", there is no graphics device")}."
					: "Sending frame data as shared textures.");
			}

			var desiredGuids = new HashSet<Guid>();

			// Build set of desired web contents and create/update each
			foreach (var state in msg.WebContents)
			{
				var guid = new Guid(state.Guid.Span);
				desiredGuids.Add(guid);

				if (_webContents.TryGetValue(guid, out var existing))
				{
					if (existing.NeedsRecreation(state))
					{
						existing.Dispose();
						_webContents.Remove(guid);
						CreateWebContent(guid, state, transport);
					}
					else
					{
						// Update the existing one
						existing.RenderHandler.SetTransport(transport);
						existing.Update(state);
					}
				}
				else
				{
					// Create a new one
					CreateWebContent(guid, state, transport);
				}
			}

			// Remove the ones not in desired state
			var toRemove = _webContents.Keys.Where(g => !desiredGuids.Contains(g)).ToList();
			foreach (var guid in toRemove)
			{
				if (_webContents.Remove(guid, out var webContent))
				{
					webContent.Dispose();
				}

				_pluginContents.Remove(guid);
			}
		}
	}

	private static void CreateWebContent(Guid guid, WebContentState state, FrameTransport transport)
	{
		Size size = new(state.Width, state.Height);
		var renderHandler = new RenderHandler(size, transport);

		WebContent webContent = new(state, _pluginContents.GetValueOrDefault(guid), url => _allowedSites is not { } sites || UrlFilter.IsAllowed(url, sites), renderHandler);

		renderHandler.FrameReady += (_, source) =>
		{
			_ = _rpc.UpdateFrame(guid, source.Handle, source.Transport, source.Id);
		};

		renderHandler.CursorChanged += (_, cursor) =>
		{
			_ = _rpc.SetCursor(new SetCursorMessage() {Guid = guid.ToByteArray(), Cursor = cursor});
		};

		webContent.WebContentEvent += (_, data) =>
		{
			_ = _rpc.WebContentEvent(guid, data.ToJsonString());
		};

		if (state.Kind != WebContentKind.Plugin)
		{
			ReportNavigation(guid, webContent);
		}

		webContent.Initialise();
		_webContents.Add(guid, webContent);
	}

	/// <summary>
	/// Reports address, title and so on. Web contents of other plugins have their own events for that.
	/// </summary>
	private static void ReportNavigation(Guid guid, WebContent webContent)
	{
		// Not set until a page is really open, it may still be redirected or blocked
		string? currentUrl = null;

		webContent.AddressChanged += (_, url) =>
		{
			currentUrl = url;
			_ = _rpc.UrlChanged(guid, url);
		};

		webContent.TitleChanged += (_, title) =>
		{
			if (currentUrl != null)
			{
				_ = _rpc.UrlChanged(guid, currentUrl, title);
			}
		};

		webContent.FaviconLoaded += (_, pixels) =>
		{
			_ = _rpc.Favicon(guid, FaviconLoader.IconSize, pixels);
		};

		webContent.OpenTabRequested += (_, url) =>
		{
			_ = _rpc.OpenTab(guid, url, webContent.Address);
		};

		webContent.NavigationBlocked += (_, url) =>
		{
			_ = _rpc.NavigationBlocked(guid, url);
		};
	}

	#endregion

	#region Imperative Actions

	private static void RpcOnNavigate(NavigateMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.Navigate(msg.Url);
		}
	}

	private static void RpcOnDebug(DebugMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.Debug();
		}
	}

	private static void RpcOnMouseButton(MouseButtonMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.HandleMouseEvent(msg);
		}
	}

	private static void RpcOnKeyEvent(KeyEventMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.HandleKeyEvent(msg);
		}
	}

	private static void RpcOnGoBack(GoBackMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.GoBack();
		}
	}

	private static void RpcOnGoForward(GoForwardMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.GoForward();
		}
	}

	private static void RpcOnPluginContent(PluginContentMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			PluginContent content = new(msg.Html, msg.Folder);
			_pluginContents[guid] = content;
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.SetContent(content);
		}
	}

	private static void RpcOnExecuteJs(ExecuteJsMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.ExecuteJs(msg.Js);
		}
	}

	private static void RpcOnInsertText(InsertTextMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.InsertText(msg.Text);
		}
	}

	private static void RpcOnReload(ReloadMessage msg)
	{
		lock (_lockIpc)
		{
			if (_isShuttingDown)
				return;

			var guid = new Guid(msg.Guid.Span);
			if (_webContents.TryGetValue(guid, out var webContent))
				webContent.Reload(msg.IgnoreCache);
		}
	}

	#endregion

	private static void WatchParentStatus(object? pid)
	{
		Console.WriteLine($"Watching parent PID {pid}");
		Process process = Process.GetProcessById((int)(pid ?? 0));
		while (true)
		{
			if (_waitHandle?.WaitOne(10) == true)
			{
				// we are shutting down because wait handle was set, so quit the monitoring thread
				return;
			}

			// process terminated but wait handle was not set, so we kill ourself
			if (process.HasExited)
			{
				Process self = Process.GetCurrentProcess();
				self.WaitForExit(1000);
				try { self.Kill(); }
				catch (InvalidOperationException) { }
			}
		}
	}

	private static Assembly? CustomAssemblyResolver(object? sender, ResolveEventArgs args)
	{
		string assemblyName = args.Name.Split(new[] {','}, 2)[0] + ".dll";

		string? assemblyPath = null;
		if (assemblyName.StartsWith("CefSharp"))
		{
			assemblyPath = Path.Combine(_cefAssemblyDir, assemblyName);
		}
		else if (assemblyName.StartsWith("TerraFX"))
		{
			assemblyPath = Path.Combine(_dalamudAssemblyDir, assemblyName);
		}

		if (assemblyPath == null) { return null; }

		if (!File.Exists(assemblyPath))
		{
			Console.Error.WriteLine($"Could not find assembly `{assemblyName}` at search path `{assemblyPath}`");
			return null;
		}

		return Assembly.LoadFile(assemblyPath);
	}
}