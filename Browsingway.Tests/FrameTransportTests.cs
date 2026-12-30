using Browsingway.Common.Ipc;
using Browsingway.Services;
using Browsingway.UI;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using System.Collections.Concurrent;
using System.Numerics;

namespace Browsingway.Tests;

/// <summary>
/// The ways the frame data gets from the renderer into the game. Shared memory is what users with Wine get if their system can't share textures.
/// </summary>
public sealed class FrameTransportTests(RendererFixture fixture) : UiTest(fixture)
{
	private const uint _red = 0xFFFF0000;
	private const uint _blue = 0xFF0000FF;
	private const uint _white = 0xFFFFFFFF;

	private readonly List<string> _wrongPixels = [];
	private Vector2 _windowSize = new(640, 480);
	private uint? _expectedPixel; // checked in every frame
	private bool _hasBrokenProbe;

	protected override Vector2 ContentPos => new(100, 100);

	private TextureFactory Textures => Fixture.RenderProcess.Textures;

	protected override void DisposeWindow()
	{
		Textures.Setting = RendererFixture.DefaultTransport;
		if (_hasBrokenProbe) Textures.OnRendererReady(Fixture.LastReady!);
	}

	[RendererTheory]
	[InlineData(FrameTransportSetting.SharedTexture)]
	[InlineData(FrameTransportSetting.SharedMemory)]
	public void OverlaysShowTheirPage(FrameTransportSetting transport)
	{
		OverlayWindow window = Open(transport, "<body style='margin: 0; background: rgb(255, 0, 0)'>");

		WaitUntil(() => ReadPixel(window) == _red, "the page is painted");
		Assert.Equal(transport == FrameTransportSetting.SharedMemory, window.Texture is ImGuiUploadedTexture);
	}

	[RendererFact]
	public void ChangesArriveInTheSameTexture()
	{
		OverlayWindow window = Open(FrameTransportSetting.SharedMemory,
			"""
			<body style="margin: 0; background: rgba(255, 255, 255, 0.5)">
			<div id="box" style="width: 100px; height: 100px"></div>
			<script>setTimeout(() => { box.style.background = 'rgb(255, 0, 0)'; }, 1500)</script>
			""");
		WaitUntil(() => ReadPixel(window) == 0x80FFFFFF, "the page is painted");
		ImGuiTexture? texture = window.Texture;

		WaitUntil(() => ReadPixel(window, 10, 10) == _red, "the box has changed");

		Assert.Equal($"{0x80FFFFFF:X8}", $"{ReadPixel(window):X8}");
		Assert.Same(texture, window.Texture);
	}

	/// <summary>
	/// Every size needs new memory and a new texture, the old one has to stay until the new one has a frame.
	/// </summary>
	[RendererFact]
	public void ResizingNeverShowsBlankFrames()
	{
		OverlayWindow window = Open(FrameTransportSetting.SharedMemory, "<body style='margin: 0; background: white'>");
		WaitUntil(() => ReadPixel(window, 100, 100) == _white, "the page is painted");
		ImGuiTexture? texture = window.Texture;
		Vector2 size = texture!.Size;

		_expectedPixel = _white;
		for (int i = 0; i < 40; i++)
		{
			_windowSize -= new Vector2(4, 2);
			Run(0.03);
		}

		WaitUntil(() => window.Texture!.Size.X <= _windowSize.X, "the texture has the final size");
		_expectedPixel = null;

		Assert.True(window.Texture!.Size.X < size.X);
		Assert.Empty(_wrongPixels);
	}

	/// <summary>
	/// Dropdowns are painted separately and put on top of the page.
	/// </summary>
	[RendererTheory]
	[InlineData(FrameTransportSetting.SharedTexture)]
	[InlineData(FrameTransportSetting.SharedMemory)]
	public void DropdownsAppearAndDisappear(FrameTransportSetting transport)
	{
		// As wide as the page, so its list covers the checked pixel with every scaling of Windows
		OverlayWindow window = Open(transport,
			"""
			<body style="margin: 0; background: rgb(0, 0, 255)">
			<select style="display: block; width: 100vw; height: 40px"><option>1<option>2<option>3<option>4<option>5</select>
			""");
		WaitUntil(() => ReadPixel(window, 300, 120) == _blue, "the page is painted");

		MoveMouse(300, 20);
		Click();
		WaitUntil(() => ReadPixel(window, 300, 120) != _blue, "the dropdown is open");
		Assert.Equal($"{_blue:X8}", $"{ReadPixel(window, 300, 440):X8}");

		MoveMouse(300, 440);
		Click();
		WaitUntil(() => ReadPixel(window, 300, 120) == _blue, "the dropdown is gone");
	}

	[RendererFact]
	public void SharedMemoryIsUsedIfTexturesCantBeShared()
	{
		List<string> log = [];
		Fixture.Dalamud.LogWritten += log.Add;
		Textures.Setting = FrameTransportSetting.Auto;

		// A renderer whose textures can't be opened, like with some versions of Wine
		_hasBrokenProbe = true;
		Textures.OnRendererReady(new RendererReadyMessage { HasDxSharedTexturesSupport = true, ProbeTextureHandle = 0x1234 });
		Fixture.Dalamud.LogWritten -= log.Add;

		Assert.Equal(FrameTransport.SharedMemory, Textures.Transport);
		Assert.Contains(log, l => l.StartsWith("[WRN]") && l.Contains("shared memory"));

		OverlayWindow window = Open(null, "<body style='margin: 0; background: rgb(255, 0, 0)'>");
		WaitUntil(() => ReadPixel(window) == _red, "the page is painted");
		Assert.IsType<ImGuiUploadedTexture>(window.Texture);

		// The user can still insist, the page stays open
		Textures.Setting = FrameTransportSetting.SharedTexture;
		Assert.Equal(FrameTransport.SharedTexture, Textures.Transport);
		WaitUntil(() => window.Texture is ImGuiSharedTexture && ReadPixel(window) == _red, "the frame data comes as a shared texture");
		Assert.Equal(1, Server.Hits("/page"));
	}

	/// <summary>
	/// Changing the setting needs no restart, and the log says what is used.
	/// </summary>
	[RendererFact]
	public void TransportChangesWhileThePageStaysOpen()
	{
		ConcurrentQueue<string> log = new();
		Fixture.Dalamud.LogWritten += log.Enqueue;
		int renderer = Fixture.RenderProcess.Process.Id;
		OverlayWindow window = Open(FrameTransportSetting.SharedTexture, "<body style='margin: 0; background: rgb(255, 0, 0)'>");
		WaitUntil(() => window.Texture is ImGuiSharedTexture && ReadPixel(window) == _red, "the frame data comes as a shared texture");

		Textures.Setting = FrameTransportSetting.SharedMemory;
		WaitUntil(() => window.Texture is ImGuiUploadedTexture && ReadPixel(window) == _red, "the frame data comes through shared memory");
		WaitUntil(() => log.Any(l => l.StartsWith("[INF]") && l.Contains("[Render]: Sending frame data through shared memory")), "the renderer logs shared memory");

		log.Clear();
		Textures.Setting = FrameTransportSetting.SharedTexture;
		WaitUntil(() => window.Texture is ImGuiSharedTexture && ReadPixel(window) == _red, "the frame data comes as a shared texture again");
		WaitUntil(() => log.Any(l => l.StartsWith("[INF]") && l.Contains("[Render]: Sending frame data as shared textures")), "the renderer logs shared textures");
		Fixture.Dalamud.LogWritten -= log.Enqueue;

		Assert.Equal(1, Server.Hits("/page"));
		Assert.Equal(renderer, Fixture.RenderProcess.Process.Id);
	}

	[RendererFact]
	public void RendererWithoutGraphicsDeviceNeedsSharedMemory()
	{
		_hasBrokenProbe = true;
		Textures.Setting = FrameTransportSetting.Auto;

		Textures.OnRendererReady(new RendererReadyMessage { HasDxSharedTexturesSupport = false });

		Assert.Equal(FrameTransport.SharedMemory, Textures.Transport);
	}

	/// <summary>
	/// Shows a page in an overlay.
	/// </summary>
	/// <param name="transport">Null to keep the current setting.</param>
	private OverlayWindow Open(FrameTransportSetting? transport, string html)
	{
		if (transport != null) Textures.Setting = transport.Value;

		Server.Page("/page", html);
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Transport", Url = Server.Url("/page") });
		OverlayWindow window = WindowSystem.Windows.OfType<OverlayWindow>().Single();
		WaitUntil(() => window.Texture != null && Server.Hits("/page") > 0, "the overlay has a frame");
		return window;
	}

	private uint? ReadPixel(OverlayWindow window, int x = 300, int y = 300)
	{
		return window.Texture is { } texture ? Fixture.Graphics.ReadPixel(texture, x, y) : null;
	}

	// Dalamud's window system needs services of a running game, this is the relevant part of it
	protected override void Draw()
	{
		foreach (OverlayWindow window in WindowSystem.Windows.OfType<OverlayWindow>())
		{
			if (!window.DrawConditions()) continue;

			window.PreDraw();
			ImGui.SetNextWindowPos(ContentPos);
			ImGui.SetNextWindowSize(_windowSize);
			if (ImGui.Begin(window.WindowName, window.Flags)) window.Draw();
			ImGui.End();
			window.PostDraw();

			// What the user would see in this frame
			if (_expectedPixel != null && ReadPixel(window, 100, 100) != _expectedPixel)
			{
				_wrongPixels.Add($"{ReadPixel(window, 100, 100):X8}");
			}
		}
	}
}
