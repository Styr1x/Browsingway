using Browsingway.Common;
using Browsingway.Common.Ipc;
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
		ulong handle = 0;
		void OnTexture(UpdateTextureMessage msg)
		{
			if (new Guid(msg.Guid.Span) == _guid) handle = msg.TextureHandle;
		}

		_fixture.Rpc.UpdateTexture += OnTexture;
		Sync("/partial");
		_fixture.WaitUntil(() => _server.Hits("/changed") > 0, "the box has changed");
		_fixture.Run(0.5);
		_fixture.Rpc.UpdateTexture -= OnTexture;

		using UI.ImGuiSharedTexture texture = new((TerraFX.Interop.Windows.HANDLE)handle);
		Assert.Equal($"{0xFFFF0000:X8}", $"{_fixture.Graphics.ReadPixel(texture, 10, 10):X8}");
		Assert.Equal($"{0x80FFFFFF:X8}", $"{_fixture.Graphics.ReadPixel(texture, 200, 200):X8}");
	}

	/// <summary>
	/// Gets a pixel of the first complete picture.
	/// </summary>
	private uint PaintPage(string path)
	{
		uint? pixel = null;
		void OnTexture(UpdateTextureMessage msg)
		{
			if (new Guid(msg.Guid.Span) != _guid) return;
			using UI.ImGuiSharedTexture texture = new((TerraFX.Interop.Windows.HANDLE)msg.TextureHandle);
			pixel = _fixture.Graphics.ReadPixel(texture, 200, 200);
		}

		_fixture.Rpc.UpdateTexture += OnTexture;
		Sync(path);
		_fixture.WaitUntil(() => _server.Hits(path) > 0, "the page is open");
		_fixture.Run(0.5);

		// The first picture may be from before the page was loaded, resizing gives a new one
		pixel = null;
		Sync(path, 410);
		_fixture.WaitUntil(() => pixel != null, "the page is painted");
		_fixture.Rpc.UpdateTexture -= OnTexture;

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
			_ = _fixture.Rpc.SyncOverlays([CreateState(current, "/page", 400)]);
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
		void OnPageEvent(PageEventMessage msg)
		{
			if (new Guid(msg.Guid.Span) == _guid && msg.Json.Contains("\"second\"")) Interlocked.Increment(ref loaded);
		}

		_fixture.Rpc.PageEvent += OnPageEvent;
		_fixture.Dalamud.LogWritten += OnLog;

		// Everything arrives while the browser is still created
		OverlayState CreateState(string url) => new()
		{
			Guid = _guid.ToByteArray(), Id = ".plugin-Early", Url = hasOwnContent ? PageContent.Address : _server.Url(url), Width = 400, Height = 300, Framerate = 60,
			Zoom = 100, CustomCss = "", CustomJs = "", Kind = PageKind.Plugin, Transparent = true
		};
		if (hasOwnContent) _ = _fixture.Rpc.SetPageContent(_guid, First, null);
		_ = _fixture.Rpc.SyncOverlays([CreateState("/early-1")]);
		if (hasOwnContent)
		{
			_ = _fixture.Rpc.SetPageContent(_guid, First, null);
			_ = _fixture.Rpc.SetPageContent(_guid, Second, null);
		}

		_ = _fixture.Rpc.SyncOverlays([CreateState("/early-2")]);

		_fixture.WaitUntil(() => loaded > 0, "the second page is loaded");

		// The same content again doesn't reload the page
		if (hasOwnContent) _ = _fixture.Rpc.SetPageContent(_guid, Second, null);
		_fixture.Run(0.5);
		_fixture.Dalamud.LogWritten -= OnLog;
		_fixture.Rpc.PageEvent -= OnPageEvent;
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
			_ = _fixture.Rpc.SyncOverlays(Enumerable.Range(0, 5).Select(i => new OverlayState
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
	[InlineData(PageKind.Overlay, true)]
	[InlineData(PageKind.Plugin, true)]
	[InlineData(PageKind.BrowserTab, false)]
	public async Task OnlyWebsitesInTheBrowserCantReachLocalPrograms(PageKind kind, bool isAllowed)
	{
		OverlayState CreateState(string url) => new()
		{
			Guid = _guid.ToByteArray(), Id = $"Local-{kind}", Url = url, Width = 400, Height = 300, Framerate = 60, Zoom = 100, CustomCss = "", CustomJs = "",
			Kind = kind, Transparent = true
		};
		string start = _server.Url($"/start-{kind}");
		_server.Page($"/start-{kind}", "<script>fetch('/started')</script>");
		_ = _fixture.Rpc.SyncOverlays([CreateState(start)]);
		_fixture.WaitUntil(() => _server.Hits("/started") == 1, "the first page is open");

		using FakeWebsite website = await FakeWebsite.Attach(_fixture.RemoteDebuggingPort, start,
			$$"""
			<script>
			fetch('{{_server.Url("/act-http")}}', { mode: 'no-cors' }).catch(() => fetch('/http-failed'));
			new WebSocket('{{_server.Url("/act-ws").Replace("http", "ws")}}').onerror = () => fetch('/ws-failed');
			</script>
			""");
		_ = _fixture.Rpc.SyncOverlays([CreateState(FakeWebsite.Url)]);

		if (isAllowed)
		{
			_fixture.WaitUntil(() => _server.Hits("/act-http") == 1 && _server.Hits("/act-ws") == 1, "the program gets both requests");
		}
		else
		{
			// The website gets an error instead of waiting forever
			_fixture.WaitUntil(() => website.Hits("/http-failed") == 1 && website.Hits("/ws-failed") == 1, "the website knows that it failed");
			Assert.Equal((0, 0), (_server.Hits("/act-http"), _server.Hits("/act-ws")));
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
		_ = _fixture.Rpc.SyncOverlays([CreateState(_guid, path, width)]);
	}

	private OverlayState CreateState(Guid guid, string path, int width) => new()
	{
		Guid = guid.ToByteArray(), Id = "Test", Url = _server.Url(path), Width = width, Height = 300,
		Framerate = 60, Zoom = 100, CustomCss = "", CustomJs = "", Transparent = true
	};

	[LibraryImport("ntdll.dll")]
	private static partial int NtSuspendProcess(nint process);

	[LibraryImport("ntdll.dll")]
	private static partial int NtResumeProcess(nint process);
}
