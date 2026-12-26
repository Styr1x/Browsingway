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
	public void OverlaysStayTransparent()
	{
		uint? pixel = null;
		void OnTexture(UpdateTextureMessage msg)
		{
			if (new Guid(msg.Guid.Span) != _guid) return;
			using UI.ImGuiSharedTexture texture = new((TerraFX.Interop.Windows.HANDLE)msg.TextureHandle);
			pixel = _fixture.Graphics.ReadPixel(texture, 200, 200);
		}

		_fixture.Rpc.UpdateTexture += OnTexture;
		Sync("/empty");
		_fixture.WaitUntil(() => pixel != null, "the page is painted");
		_fixture.Rpc.UpdateTexture -= OnTexture;

		Assert.Equal(0u, pixel);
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
#endif

	private void Track() => _fixture.Rpc.UrlChanged += OnUrlChanged;

	private void OnUrlChanged(UrlChangedMessage msg)
	{
		if (new Guid(msg.Guid.Span) == _guid) _url = msg.Url;
	}

	private void Sync(string path, int width = 400)
	{
		_ = _fixture.Rpc.SyncOverlays([
			new OverlayState
			{
				Guid = _guid.ToByteArray(), Id = "Test", Url = _server.Url(path), Width = width, Height = 300,
				Framerate = 30, Zoom = 100, CustomCss = "", CustomJs = ""
			}
		]);
	}

	[LibraryImport("ntdll.dll")]
	private static partial int NtSuspendProcess(nint process);

	[LibraryImport("ntdll.dll")]
	private static partial int NtResumeProcess(nint process);
}
