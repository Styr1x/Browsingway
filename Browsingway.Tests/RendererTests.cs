using Browsingway.Common;
using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using Browsingway.Services;
using Browsingway.UI;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;

namespace Browsingway.Tests;

/// <summary>
/// Talks to the renderer directly, without any plugin UI.
/// </summary>
[Collection(UiCollection.Name)]
public sealed partial class RendererTests : IDisposable
{
	private readonly RendererFixture _fixture;
	private readonly TestServer _server = new();
	private readonly Guid _guid = Guid.NewGuid();
	private string _url = "";

	public RendererTests(RendererFixture fixture)
	{
		_fixture = fixture;
	}

	public void Dispose()
	{
		if (_url.Length > 0)
		{
			_fixture.Rpc.UrlChanged -= OnUrlChanged;
		}

		_server.Dispose();
	}

	[RendererFact]
	public void SyncKeepsThePageAfterRedirectAndNavigation()
	{
		_server.Redirect("/start", "/landed")
			.Page("/landed", "<script>setTimeout(() => location.href = '/inside', 300)</script>");
		Track();

		Sync("/start", 400);
		_fixture.WaitUntil(() => _url == _server.Url("/inside"), "the page has navigated");
		Sync("/start", 500);
		_fixture.Run(1.5);

		Assert.Equal(_server.Url("/inside"), _url);
		Assert.Equal(1, _server.Hits("/start"));
	}

	[RendererFact]
	public void ChangedUrlNavigates()
	{
		Track();
		Sync("/first");
		_fixture.WaitUntil(() => _url == _server.Url("/first"), "the first page is open");

		Sync("/second");
		_fixture.WaitUntil(() => _url == _server.Url("/second"), "the second page is open");
	}

	[RendererFact]
	public void NavigatingToTheCurrentUrlReloads()
	{
		Track();
		Sync("/page");
		_fixture.WaitUntil(() => _url == _server.Url("/page") && _server.Hits("/page") == 1, "the page is open");
		_fixture.Run(0.3);

		_ = _fixture.Rpc.Navigate(_guid, _server.Url("/page"));
		_fixture.WaitUntil(() => _server.Hits("/page") == 2, "the page gets reloaded");
	}

	[RendererFact]
	public void OverlaysStayTransparent() => Assert.Equal(0u, PaintPage("/empty"));

	[RendererFact]
	public void HalfTransparentContentKeepsItsColor()
	{
		_server.Page("/half", "<body style='margin: 0; background: rgba(255, 255, 255, 0.5)'>");

		Assert.Equal($"{0x80FFFFFF:X8}", $"{PaintPage("/half"):X8}");
	}

	[RendererFact]
	public void PartialUpdatesKeepTheRestOfThePicture()
	{
		_server.Page("/partial",
			"""
			<body style="margin: 0; background: rgba(255, 255, 255, 0.5)">
			<div id="box" style="width: 40px; height: 40px"></div>
			<script>setTimeout(() => { box.style.background = 'rgb(255, 0, 0)'; fetch('/changed'); }, 1500)</script>
			""");
		UpdateFrameMessage? announced = null;
		void OnFrame(UpdateFrameMessage msg)
		{
			if (new Guid(msg.Guid.Span) == _guid) announced = msg;
		}

		_fixture.Rpc.UpdateFrame += OnFrame;
		Sync("/partial");
		_fixture.WaitUntil(() => _server.Hits("/changed") > 0, "the box has changed");
		_fixture.Run(0.5);
		_fixture.Rpc.UpdateFrame -= OnFrame;

		using ImGuiTexture texture = _fixture.RenderProcess.Textures.Create(announced!);
		Assert.Equal($"{0xFFFF0000:X8}", $"{_fixture.Graphics.ReadPixel(texture, 10, 10):X8}");
		Assert.Equal($"{0x80FFFFFF:X8}", $"{_fixture.Graphics.ReadPixel(texture, 200, 200):X8}");
	}

	/// <summary>
	/// Gets a pixel of the first complete picture.
	/// </summary>
	private uint PaintPage(string path)
	{
		uint? pixel = null;
		void OnFrame(UpdateFrameMessage msg)
		{
			if (new Guid(msg.Guid.Span) != _guid) return;
			using ImGuiTexture texture = _fixture.RenderProcess.Textures.Create(msg);
			pixel = _fixture.Graphics.ReadPixel(texture, 200, 200);
		}

		_fixture.Rpc.UpdateFrame += OnFrame;
		Sync(path);
		_fixture.WaitUntil(() => _server.Hits(path) > 0, "the page is open");
		_fixture.Run(0.5);

		// The first picture may be from before the page was loaded, resizing gives a new one
		pixel = null;
		Sync(path, 410);
		_fixture.WaitUntil(() => pixel != null, "the page is painted");
		_fixture.Rpc.UpdateFrame -= OnFrame;

		return pixel!.Value;
	}

	[RendererFact]
	public void ClosingPagesWhileTheyArePaintedDoesNotCrash()
	{
		int process = _fixture.RenderProcess.Process.Id;
		Guid current = Guid.Empty;
		using AutoResetEvent isOpen = new(false);
		void OnUrlChanged(UrlChangedMessage msg)
		{
			if (new Guid(msg.Guid.Span) == current) isOpen.Set();
		}

		// Every round closes the page before, right when it gets painted for the first time.
		// Depends on timing: a failure is a real bug, but a pass is no proof.
		_fixture.Rpc.UrlChanged += OnUrlChanged;
		for (int i = 0; i < 60; i++)
		{
			current = Guid.NewGuid();
			_ = _fixture.Sync([CreateState(current, "/page", 400)]);
			Assert.True(isOpen.WaitOne(TimeSpan.FromSeconds(5)), $"Page {i} was not opened");
		}

		_fixture.Rpc.UrlChanged -= OnUrlChanged;

		Assert.Equal(process, _fixture.RenderProcess.Process.Id);
		Assert.False(_fixture.RenderProcess.Process.HasExited);
	}

	[RendererFact]
	public void HangingRendererDoesNotBlockTheGame()
	{
		nint process = _fixture.RenderProcess.Process.Handle;
		Stopwatch stopwatch;
		NtSuspendProcess(process);
		try
		{
			stopwatch = Stopwatch.StartNew();
			for (int i = 0; i < 100; i++)
			{
				_ = _fixture.Rpc.MouseButton(new MouseButtonMessage { Guid = _guid.ToByteArray(), X = i });
			}

			stopwatch.Stop();
		}
		finally
		{
			NtResumeProcess(process);
		}

		Assert.True(stopwatch.ElapsedMilliseconds < 200, $"Sending took {stopwatch.ElapsedMilliseconds} ms");
	}

	[RendererFact]
	public void RestartStartsANewProcess()
	{
		int oldProcess = _fixture.RenderProcess.Process.Id;
		int ready = _fixture.ReadyCount;

		Assert.True(_fixture.RenderProcess.Restart(false));
		_fixture.WaitUntil(() => _fixture.ReadyCount > ready, "the new renderer is ready", 20);

		Assert.NotEqual(oldProcess, _fixture.RenderProcess.Process.Id);
	}

	[RendererFact]
	public void CrashedRendererGetsReplaced()
	{
		int ready = _fixture.ReadyCount;

		_fixture.RenderProcess.Process.Kill();
		_fixture.WaitUntil(() => _fixture.ReadyCount > ready, "the new renderer is ready", 20);

		// Messages arrive in both directions
		Track();
		Sync("/after-crash");
		_fixture.WaitUntil(() => _url == _server.Url("/after-crash"), "the page is open");
	}

	/// <summary>
	/// The tone is not audible, but Windows can still measure it.
	/// </summary>
	[RendererFact]
	public void MutedPagesAreSilentFromTheStart()
	{
		Assert.SkipUnless(AudioMeter.IsAvailable, "No audio device");
		_server.Page("/tone",
			"""
			<script>
			const context = new AudioContext(), tone = context.createOscillator(), volume = context.createGain();
			tone.frequency.value = 18000;
			volume.gain.value = 0.001;
			tone.connect(volume).connect(context.destination);
			tone.start();
			setTimeout(() => fetch('/playing'), 500);
			</script>
			""");
		void SyncTone(bool isMuted)
		{
			WebContentState state = CreateState(_guid, "/tone", 400);
			state.Muted = isMuted;
			_ = _fixture.Sync([state]);
		}

		float peak = 0;
		void Measure() => peak = Math.Max(peak, AudioMeter.GetPeak());

		SyncTone(isMuted: true);
		_fixture.WaitUntil(() => _server.Hits("/playing") == 1, "the page plays the tone", tick: Measure);
		_fixture.Run(1, Measure);
		Assert.Equal(0, peak);

		// Another page of the same overlay stays muted
		_ = _fixture.Rpc.Navigate(_guid, _server.OtherUrl("/tone"));
		_fixture.WaitUntil(() => _server.Hits("/playing") == 2, "the other page plays the tone", tick: Measure);
		_fixture.Run(1, Measure);
		Assert.Equal(0, peak);

		SyncTone(isMuted: false);
		_fixture.WaitUntil(() => AudioMeter.GetPeak() > 0, "the tone can be measured without muting");
	}

	/// <summary>
	/// Only transparent parts let clicks through to the game. Fails with the old code if Windows scaling is not 100%.
	/// </summary>
	[RendererFact]
	public void TransparencyIsCheckedAtTheRealPosition()
	{
		// 100 pixels of the screen, no matter how Windows is scaled
		_server.Page("/box", "<body style='margin: 0'><div style='background: red; width: calc(100px / var(--scale)); height: calc(100px / var(--scale))'></div>"
			+ "<script>document.body.style.setProperty('--scale', devicePixelRatio); requestAnimationFrame(() => requestAnimationFrame(() => fetch('/painted')))</script>");
		Cursor? cursor = null;
		void OnSetCursor(SetCursorMessage msg)
		{
			if (new Guid(msg.Guid.Span) == _guid) cursor = msg.Cursor;
		}

		_fixture.Rpc.SetCursor += OnSetCursor;
		_ = _fixture.Sync([CreateState(_guid, "/box", 400)]);
		_fixture.WaitUntil(() => _server.Hits("/painted") == 1, "the box is painted");
		_fixture.Run(0.5);

		bool IsClickThrough(float x)
		{
			_ = _fixture.Rpc.MouseButton(new MouseButtonMessage { Guid = _guid.ToByteArray(), X = x, Y = 50 });
			_fixture.Run(0.2);
			return cursor == Cursor.BrowsingwayNoCapture;
		}

		Assert.True(IsClickThrough(350));
		Assert.False(IsClickThrough(20));
		Assert.False(IsClickThrough(95));
		Assert.True(IsClickThrough(105));
		Assert.True(IsClickThrough(150));
		_fixture.Rpc.SetCursor -= OnSetCursor;
	}

	/// <summary>
	/// E.g. the renderer of a game that was just closed. Chromium used to open a window with the parameters of the second one.
	/// </summary>
	[RendererFact]
	public void SecondRendererWithTheSameCacheGivesUp()
	{
		_ = _fixture.Rpc;
		string name = $"BrowsingwayTests{Guid.NewGuid():N}";
		using BrowsingwayRpc rpc = new(name);
		bool isReady = false;
		rpc.RendererReady += _ => isReady = true;
		using Process second = Process.Start(new ProcessStartInfo(Path.Combine(DevPaths.PluginDir, "renderer", "Browsingway.Renderer.exe"),
			RenderParamsSerializer.Serialize(new RenderParams
			{
				ParentPid = Environment.ProcessId,
				DalamudAssemblyDir = AppContext.BaseDirectory,
				CefAssemblyDir = Path.Combine(DevPaths.InstalledConfigDir, "dependencies", "cef"),
				CefCacheDir = _fixture.RenderProcess.CacheDir,
				DxgiAdapterLuidLow = DxHandler.AdapterLuid.LowPart,
				DxgiAdapterLuidHigh = DxHandler.AdapterLuid.HighPart,
				KeepAliveHandleName = $"{name}KeepAlive",
				IpcChannelName = name
			})) { UseShellExecute = false, CreateNoWindow = true })!;

		_fixture.WaitUntil(() => second.HasExited, "the second renderer gives up");
		_fixture.Run(1);

		Assert.Equal(1, second.ExitCode);
		Assert.False(isReady);
		Assert.False(_fixture.RenderProcess.Process.HasExited);
		Assert.Equal([], NativeWindows.GetTitles(_fixture.RenderProcess.Process.Id));
	}

	/// <summary>
	/// E.g. if it can't find the graphics card of the game.
	/// </summary>
	[RendererFact]
	public unsafe void RendererWithoutGraphicsDeviceUsesSharedMemory()
	{
		_ = _fixture.Rpc;
		_server.Page("/red", "<body style='margin: 0; background: rgb(255, 0, 0)'>");
		string name = $"BrowsingwayTests{Guid.NewGuid():N}";
		DirectoryInfo cache = Directory.CreateTempSubdirectory("BrowsingwayTests");
		using BrowsingwayRpc rpc = new(name);
		RendererReadyMessage? ready = null;
		UpdateFrameMessage? announced = null;
		rpc.RendererReady += msg => ready = msg;
		rpc.UpdateFrame += msg => announced = msg;
		using Process renderer = Process.Start(new ProcessStartInfo(Path.Combine(DevPaths.PluginDir, "renderer", "Browsingway.Renderer.exe"),
			RenderParamsSerializer.Serialize(new RenderParams
			{
				ParentPid = Environment.ProcessId,
				DalamudAssemblyDir = AppContext.BaseDirectory,
				CefAssemblyDir = Path.Combine(DevPaths.InstalledConfigDir, "dependencies", "cef"),
				CefCacheDir = cache.FullName,
				DxgiAdapterLuidLow = 0x12345,
				DxgiAdapterLuidHigh = 0x678,
				KeepAliveHandleName = $"{name}KeepAlive",
				IpcChannelName = name
			})) { UseShellExecute = false, CreateNoWindow = true })!;

		try
		{
			_fixture.WaitUntil(() => ready != null, "the renderer is ready", 20);
			Assert.False(ready!.HasDxSharedTexturesSupport);

			// Even if the plugin asks for shared textures
			_ = rpc.SyncWebContents([CreateState(_guid, "/red", 400)]);
			_fixture.WaitUntil(() => announced != null, "the page is painted");
			Assert.Equal(FrameTransport.SharedMemory, announced!.Transport);

			// The first frame may be from before the page was loaded
			using SharedFrameReader frames = SharedFrameReader.Open(renderer.Handle, (nint)announced.Handle, announced.BufferId);
			uint pixel = 0;
			_fixture.WaitUntil(() =>
			{
				if (frames.TryTake(out byte* pixels, out _))
				{
					pixel = ((uint*)pixels)[(200 * frames.Width) + 200];
					frames.Release();
				}

				return pixel == 0xFFFF0000;
			}, "the page is red");
		}
		finally
		{
			using (EventWaitHandle keepAlive = new(false, EventResetMode.ManualReset, $"{name}KeepAlive"))
			{
				keepAlive.Set();
			}

			if (!renderer.WaitForExit(5000)) renderer.Kill(true);
			try
			{
				cache.Delete(true);
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				// Chromium still has files open, Windows cleans up
			}
		}
	}

	[RendererFact]
	public void EveryGameHasItsOwnCache()
	{
		RenderProcessManager first = _fixture.RenderProcess;
		string configDir = Path.GetDirectoryName(first.CacheDir)!;
		DependencyManager dependencies = new(_fixture.Dalamud.Services, DevPaths.PluginDir, DevPaths.InstalledConfigDir);

		// Any other running process can take the place of the second game
		RenderProcessManager second = new(_fixture.Dalamud.Services, first.Process.Id, DevPaths.PluginDir, configDir, dependencies, 0);
		bool isReady = false;
		second.Rpc!.RendererReady += _ => isReady = true;
		second.Start();
		_fixture.WaitUntil(() => isReady, "the second game has a renderer", 20);
		_fixture.Run(1);
		Assert.Equal(first.CacheDir + "-2", second.CacheDir);
		Assert.False(second.Process.HasExited);
		Assert.Equal([], NativeWindows.GetTitles(first.Process.Id));
		second.Dispose();

		// Available again as soon as the game is closed
		using RenderProcessManager third = new(_fixture.Dalamud.Services, first.Process.Id, DevPaths.PluginDir, configDir, dependencies, 0);
		Assert.Equal(first.CacheDir + "-2", third.CacheDir);
	}

	/// <summary>
	/// The process object was never started then, waiting for it throws.
	/// </summary>
	[Fact]
	public void CacheIsReleasedAfterAFailedRestart()
	{
		DirectoryInfo directory = Directory.CreateTempSubdirectory("BrowsingwayTests");
		string executable = Path.Combine(directory.CreateSubdirectory("renderer").FullName, "Browsingway.Renderer.exe");
		File.Copy(Path.Combine(Environment.SystemDirectory, "hostname.exe"), executable); // exits immediately
		DependencyManager dependencies = new(_fixture.Dalamud.Services, DevPaths.PluginDir, DevPaths.InstalledConfigDir);
		RenderProcessManager manager = new(_fixture.Dalamud.Services, Random.Shared.Next(), directory.FullName, directory.FullName, dependencies, 0);
		bool hasFailed = false;
		void OnLog(string line) => hasFailed |= line.Contains("Failed to restart render process");
		_fixture.Dalamud.LogWritten += OnLog;

		manager.Start();
		Assert.True(manager.Process.WaitForExit(5000));
		File.Delete(executable);
		_fixture.WaitUntil(() => hasFailed, "the restart fails", tick: manager.EnsureRenderProcessIsAlive);
		_fixture.Dalamud.LogWritten -= OnLog;
		manager.Dispose();

		using (File.Open(manager.CacheDir + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
		{
		}

		directory.Delete(true);
	}

	[RendererTheory]
	[InlineData(false)]
	[InlineData(true)]
	public void ChangesBeforeTheBrowserIsReadyAreNotLost(bool hasOwnContent)
	{
		List<string> errors = [];
		void OnLog(string line)
		{
			if (line.Contains("Exception")) lock (errors) errors.Add(line);
		}

		const string First = "<script>browsingway.postMessage('first')</script>";
		const string Second = "<script>browsingway.postMessage('second')</script>";
		_server.Page("/early-1", First).Page("/early-2", Second);
		int loaded = 0;
		void OnWebContentEvent(WebContentEventMessage msg)
		{
			if (new Guid(msg.Guid.Span) == _guid && msg.Json.Contains("\"second\"")) Interlocked.Increment(ref loaded);
		}

		_fixture.Rpc.WebContentEvent += OnWebContentEvent;
		_fixture.Dalamud.LogWritten += OnLog;

		// Everything arrives while the browser is still created
		WebContentState CreateState(string url) => new()
		{
			Guid = _guid.ToByteArray(), Id = ".plugin-Early", Url = hasOwnContent ? PluginContentConstants.Address : _server.Url(url), Width = 400, Height = 300, Framerate = 60,
			Zoom = 100, CustomCss = "", CustomJs = "", Kind = WebContentKind.Plugin, Transparent = true
		};
		if (hasOwnContent) _ = _fixture.Rpc.SetPluginContent(_guid, First, null);
		_ = _fixture.Sync([CreateState("/early-1")]);
		if (hasOwnContent)
		{
			_ = _fixture.Rpc.SetPluginContent(_guid, First, null);
			_ = _fixture.Rpc.SetPluginContent(_guid, Second, null);
		}

		_ = _fixture.Sync([CreateState("/early-2")]);

		_fixture.WaitUntil(() => loaded > 0, "the second page is loaded");

		// The same content again doesn't reload the page
		if (hasOwnContent) _ = _fixture.Rpc.SetPluginContent(_guid, Second, null);
		_fixture.Run(0.5);
		_fixture.Dalamud.LogWritten -= OnLog;
		_fixture.Rpc.WebContentEvent -= OnWebContentEvent;
		Assert.Equal(1, loaded);
		Assert.Empty(errors);
	}

	[RendererFact]
	public void RendererExitsCleanlyWhilePagesArePainted()
	{
		_server.Page("/animated", "<body><script>let i = 0; (function f() { document.body.style.background = i++ % 2 ? 'red' : 'blue'; requestAnimationFrame(f) })(); fetch('/animated-started')</script>");
		for (int round = 0; round < 3; round++)
		{
			int hits = _server.Hits("/animated-started");
			_ = _fixture.Sync(Enumerable.Range(0, 5).Select(i => new WebContentState
			{
				Guid = Guid.NewGuid().ToByteArray(), Id = $"Animated {i}", Url = _server.Url("/animated"), Width = 800, Height = 600, Framerate = 144,
				Zoom = 100, CustomCss = "", CustomJs = "", Transparent = true
			}).ToList());
			_fixture.WaitUntil(() => _server.Hits("/animated-started") >= hits + 5, "the pages are painted");
			_fixture.Run(0.3);

			// The exit code is only available for processes that were opened before
			using System.Diagnostics.Process process = System.Diagnostics.Process.GetProcessById(_fixture.RenderProcess.Process.Id);
			_ = process.SafeHandle;
			int ready = _fixture.ReadyCount;
			_fixture.RenderProcess.Restart(false);
			_fixture.WaitUntil(() => _fixture.ReadyCount > ready, "the new renderer is ready", 20);

			// Not killed and not crashed, Chromium could store everything
			Assert.Equal(0, process.ExitCode);
		}
	}

#if DEBUG
	[RendererFact]
	public void RestartCanWaitForADebugger()
	{
		int oldProcess = _fixture.RenderProcess.Process.Id;
		int ready = _fixture.ReadyCount;

		_fixture.RenderProcess.Restart(true);
		_fixture.WaitUntil(() => _fixture.RenderProcess.Process.Id != oldProcess, "the new process is started");
		_fixture.Run(3);
		Assert.Equal(ready, _fixture.ReadyCount);
		Assert.False(_fixture.RenderProcess.Process.HasExited);

		// A waiting process has to react to the shutdown as well
		_fixture.RenderProcess.Restart(false);
		_fixture.WaitUntil(() => _fixture.ReadyCount > ready, "the renderer is back", 20);
	}

	[RendererFact]
	public async Task PagesAreListedForRemoteDebugging()
	{
		Track();
		Sync("/debug-me");
		_fixture.WaitUntil(() => _url == _server.Url("/debug-me"), "the page is open");

		using HttpClient client = new();
		string pages = await client.GetStringAsync($"http://localhost:{_fixture.RemoteDebuggingPort}/json");

		Assert.Contains(_server.Url("/debug-me"), pages);
	}

	/// <summary>
	/// Overlays from websites connect to ACT that way.
	/// </summary>
	[RendererTheory]
	// ACT
	[InlineData(WebContentKind.Overlay, FakeWebsite.Url, true, true)]
	[InlineData(WebContentKind.Overlay, FakeWebsite.InsecureUrl, true, true)]
	[InlineData(WebContentKind.Plugin, FakeWebsite.InsecureUrl, true, true)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.Url, true, true)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.InsecureUrl, true, true)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.InsecureUrl, true, true, FakeWebsite.InsecureUrl)]
	// Any other program
	[InlineData(WebContentKind.Overlay, FakeWebsite.Url, false, true)]
	[InlineData(WebContentKind.Overlay, FakeWebsite.InsecureUrl, false, false)]
	[InlineData(WebContentKind.Plugin, FakeWebsite.Url, false, true)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.Url, false, false)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.InsecureUrl, false, false)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.Url, false, true, FakeWebsite.Url)]
	[InlineData(WebContentKind.BrowserTab, FakeWebsite.Url, false, false, "https://other.example.com/")]
	public async Task WebsitesCanOnlyReachSomeLocalPrograms(WebContentKind kind, string websiteUrl, bool isAct, bool isAllowed, string? overlayUrl = null)
	{
		// Chromium remembers its answers in the storage
		string id = $"Local-{Guid.NewGuid()}";
		WebContentState CreateState(string url) => new()
		{
			Guid = _guid.ToByteArray(), Id = id, Url = url, Width = 400, Height = 300, Framerate = 60, Zoom = 100, CustomCss = "", CustomJs = "",
			Kind = kind, Transparent = true, OverlayUrl = overlayUrl
		};
		string start = _server.Url("/start");
		_server.Page("/start", "<script>fetch('/started')</script>");
		_ = _fixture.Sync([CreateState(start)]);
		_fixture.WaitUntil(() => _server.Hits("/started") == 1, "the first page is open");

		using TestServer act = new(_fixture.ActPort);
		TestServer program = isAct ? act : _server;
		using FakeWebsite website = await FakeWebsite.Attach(_fixture.RemoteDebuggingPort, start,
			$$"""
			<script>
			fetch('{{program.Url("/act-http")}}', { mode: 'no-cors' }).catch(() => fetch('/http-failed'));
			new WebSocket('{{program.Url("/act-ws").Replace("http", "ws")}}').onerror = () => fetch('/ws-failed');
			</script>
			""");
		_ = _fixture.Sync([CreateState(websiteUrl)]);

		if (isAllowed)
		{
			_fixture.WaitUntil(() => program.Hits("/act-http") == 1 && program.Hits("/act-ws") == 1, "the program gets both requests");

			// Only the normal browser replaces http:// with https://, some overlays can't handle that
			string expected = kind == WebContentKind.BrowserTab && overlayUrl == null ? FakeWebsite.Url : websiteUrl;
			Assert.Equal(expected.TrimEnd('/'), program.LastHeader("/act-ws", "Origin"));
		}
		else
		{
			// The website gets an error instead of waiting forever
			_fixture.WaitUntil(() => website.Hits("/http-failed") == 1 && website.Hits("/ws-failed") == 1, "the website knows that it failed");
			Assert.Equal((0, 0), (program.Hits("/act-http"), program.Hits("/act-ws")));
		}
	}
#endif

	private void Track() => _fixture.Rpc.UrlChanged += OnUrlChanged;

	private void OnUrlChanged(UrlChangedMessage msg)
	{
		if (new Guid(msg.Guid.Span) == _guid) _url = msg.Url;
	}

	private void Sync(string path, int width = 400)
	{
		_ = _fixture.Sync([CreateState(_guid, path, width)]);
	}

	private WebContentState CreateState(Guid guid, string path, int width) => new()
	{
		Guid = guid.ToByteArray(), Id = "Test", Url = _server.Url(path), Width = width, Height = 300,
		Framerate = 60, Zoom = 100, CustomCss = "", CustomJs = "", Transparent = true
	};

	[LibraryImport("ntdll.dll")]
	private static partial int NtSuspendProcess(nint process);

	[LibraryImport("ntdll.dll")]
	private static partial int NtResumeProcess(nint process);
}
