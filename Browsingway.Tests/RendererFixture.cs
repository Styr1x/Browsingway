using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using Browsingway.Services;
using Browsingway.UI;
using Dalamud.Bindings.ImGui;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Browsingway.Tests;

/// <summary>
/// Everything with ImGui or the renderer runs one after the other and shares one renderer process.
/// </summary>
[CollectionDefinition(Name)]
public class UiCollection : ICollectionFixture<RendererFixture>
{
	public const string Name = "UI";
}

/// <summary>
/// Test that needs the renderer.
/// </summary>
public sealed class RendererFactAttribute : FactAttribute
{
	public RendererFactAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
		: base(sourceFilePath, sourceLineNumber)
	{
		Skip = SkipReason;
	}

	internal static string? SkipReason { get; } = DevPaths.IsCefInstalled
		? null
		: $"CEF {DependencyManager._cefVersion} is not installed. Start the game with this version of Browsingway once, it gets installed to '{DevPaths.InstalledConfigDir}'.";
}

/// <summary>
/// Test with parameters that needs the renderer.
/// </summary>
public sealed class RendererTheoryAttribute : TheoryAttribute
{
	public RendererTheoryAttribute([CallerFilePath] string? sourceFilePath = null, [CallerLineNumber] int sourceLineNumber = -1)
		: base(sourceFilePath, sourceLineNumber)
	{
		Skip = RendererFactAttribute.SkipReason;
	}
}

public sealed class RendererFixture : IDisposable
{
	private readonly DirectoryInfo _configDir = Directory.CreateTempSubdirectory("BrowsingwayTests");
	private readonly ConcurrentQueue<string> _log = new();
	private RenderProcessManager? _renderProcess;
	private volatile int _readyCount;

	public unsafe RendererFixture()
	{
		OldCacheFile = Path.Combine(_configDir.CreateSubdirectory(@"cef-cache\old").FullName, "cookies");
		File.WriteAllText(OldCacheFile, "");

		ImGui.CreateContext();
		ImGuiIOPtr io = ImGui.GetIO();
		io.Handle->IniFilename = null;
		io.DisplaySize = new System.Numerics.Vector2(1600, 1000);
		io.DeltaTime = 1 / 60f;
		io.Fonts.AddFontDefault();
		io.Fonts.Build();

		Graphics = new GraphicsDevice();
		Dalamud = new FakeDalamud((nint)Graphics.Device);
		Dalamud.LogWritten += _log.Enqueue;
	}

	internal string CacheDir => Path.Combine(_configDir.FullName, "cef-cache");

	/// <summary>A file from before the renderer was started, like in the cache of an older version.</summary>
	internal string OldCacheFile { get; }

	internal int RemoteDebuggingPort { get; } = TestServer.FindFreePort();

	/// <summary>Every page may connect to this port, like to the one of ACT.</summary>
	internal int ActPort { get; } = TestServer.FindFreePort();
	internal GraphicsDevice Graphics { get; }
	internal FakeDalamud Dalamud { get; }
	internal int ReadyCount => _readyCount;

	/// <summary>
	/// How the frame data gets here in all tests that don't choose it on their own. Set BROWSINGWAY_TEST_TRANSPORT to SharedMemory
	/// to run everything like on a system that can't share textures.
	/// </summary>
	internal static FrameTransportSetting DefaultTransport { get; } =
		Enum.TryParse(Environment.GetEnvironmentVariable("BROWSINGWAY_TEST_TRANSPORT"), out FrameTransportSetting transport) ? transport : FrameTransportSetting.Auto;

	/// <summary>What the current renderer has reported at its start.</summary>
	internal RendererReadyMessage? LastReady { get; private set; }
	internal BrowsingwayRpc Rpc => RenderProcess.Rpc!;

	/// <summary>The renderer, gets started with the first access.</summary>
	internal RenderProcessManager RenderProcess
	{
		get
		{
			if (_renderProcess == null)
			{
				DxHandler.Initialise(Dalamud.Services.PluginInterface);
				DependencyManager dependencies = new(Dalamud.Services, DevPaths.PluginDir, DevPaths.InstalledConfigDir);
				_renderProcess = new RenderProcessManager(Dalamud.Services, Environment.ProcessId, DevPaths.PluginDir, _configDir.FullName, dependencies, RemoteDebuggingPort);
				_renderProcess.AddLocalEndpoints(LocalEndpoints.Find([$"https://example.com/?OVERLAY_WS=ws://localhost:{ActPort}/ws"]));
				_renderProcess.Textures.Setting = DefaultTransport;
				_renderProcess.Rpc!.RendererReady += msg =>
				{
					LastReady = msg;
					_renderProcess.Textures.OnRendererReady(msg);
					Interlocked.Increment(ref _readyCount);
				};
				_renderProcess.Start();
				WaitUntil(() => ReadyCount > 0, "the renderer is ready", 20);
			}

			return _renderProcess;
		}
	}

	/// <summary>
	/// Sends the web contents that the renderer should have, like the plugin does it.
	/// </summary>
	internal Task Sync(IReadOnlyList<WebContentState> webContents) => Rpc.SyncWebContents(webContents, null, RenderProcess.Textures.Transport);

	/// <summary>
	/// Waits for a condition while keeping the renderer alive, like the plugin does it.
	/// </summary>
	internal void WaitUntil(Func<bool> condition, string description, int seconds = 10, Action? tick = null)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		while (!condition())
		{
			Assert.True(stopwatch.Elapsed.TotalSeconds < seconds,
				$"Timeout: {description}. Last log entries:\n{string.Join("\n", _log.TakeLast(10))}");
			_renderProcess?.EnsureRenderProcessIsAlive();
			tick?.Invoke();
			Thread.Sleep(5);
		}
	}

	/// <summary>
	/// Lets some time pass, to check that something does not happen.
	/// </summary>
	internal void Run(double seconds, Action? tick = null)
	{
		Stopwatch stopwatch = Stopwatch.StartNew();
		WaitUntil(() => stopwatch.Elapsed.TotalSeconds >= seconds, "time passes", tick: tick);
	}

	public void Dispose()
	{
		_renderProcess?.Dispose();

		// CEF subprocesses need a moment to release their files
		for (int i = 0; i < 20; i++)
		{
			try
			{
				_configDir.Delete(true);
				return;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				Thread.Sleep(100);
			}
		}
	}
}
