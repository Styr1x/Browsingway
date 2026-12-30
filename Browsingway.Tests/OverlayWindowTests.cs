using Browsingway.Common.Ipc;
using Browsingway.Interop;
using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using System.Numerics;
using TerraFX.Interop.Windows;

namespace Browsingway.Tests;

public sealed class OverlayWindowTests(RendererFixture fixture) : UiTest(fixture)
{
	private bool _isPlacedByImGui; // like in the game, otherwise at a fixed position

	protected override Vector2 ContentPos => new(100, 100);

	[RendererFact]
	public void PagesSeeHeldModifiers()
	{
		Server.Page("/click",
			"<title>click</title><body style='background: white'>text<script>addEventListener('click', e => fetch(`/ctrl-${e.ctrlKey}-shift-${e.shiftKey}-alt-${e.altKey}`))</script>");
		OverlayConfiguration overlay = new() { Name = "Modifiers", Url = Server.Url("/click") };
		Overlays.AddOrUpdateOverlay(overlay);
		WaitUntil(() => Server.Hits("/click") == 1, "the page is open");
		Run(0.5);

		MoveMouse(200, 200);
		Click();
		WaitUntil(() => Server.Hits("/ctrl-false-shift-false-alt-false") == 1, "the page gets a normal click");

		HoldKeys(VK.VK_CONTROL, VK.VK_SHIFT);
		Click();
		WaitUntil(() => Server.Hits("/ctrl-true-shift-true-alt-false") == 1, "the page gets a click with modifiers");
	}

	[RendererFact]
	public void HiddenOverlaysGiveTheKeyboardBack()
	{
		Server.Page("/keys", "<body style='background: white'>text<script>addEventListener('mousedown', () => fetch('/clicked'))</script>");
		OverlayConfiguration overlay = new() { Name = "Keyboard", Url = Server.Url("/keys") };
		Overlays.AddOrUpdateOverlay(overlay);
		WaitUntil(() => Server.Hits("/keys") == 1, "the page is open");
		Run(0.5);
		MoveMouse(200, 200);
		Click();
		WaitUntil(() => Server.Hits("/clicked") == 1, "the page gets the click");
		Assert.True(Overlays.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);

		overlay.BaseVisibility = BaseVisibility.Hidden;
		Overlays.AddOrUpdateOverlay(overlay);
		Run(0.1);

		Assert.False(Overlays.HandleWndProc(WindowsMessage.WM_KEYDOWN, 'A', 0x1E0001).Handled);
	}

	[RendererFact]
	public void FailedTexturesAreLogged()
	{
		List<string> log = [];
		Dalamud.LogWritten += log.Add;
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Broken", Url = Server.Url("/page") });
		OverlayWindow window = WindowSystem.Windows.OfType<OverlayWindow>().Single();

		// E.g. on Linux if the graphics driver can't share textures
		window.SetTexture(new UpdateFrameMessage { Guid = Guid.NewGuid().ToByteArray(), Handle = 0x1234 });
		Assert.True(window.HasRenderError);
		Run(0.1);
		Assert.Contains(log, l => l.StartsWith("[ERR]") && l.Contains("Broken"));

		WaitUntil(() => !window.HasRenderError, "the real picture replaces the error");
	}

	/// <summary>
	/// E.g. a timeline that is hidden out of combat, it has to be ready for the first pull.
	/// </summary>
	[RendererFact]
	public void HiddenOverlaysRunWithoutBeingVisibleOnce()
	{
		OverlayConfiguration overlay = new() { Name = "Hidden", Url = Server.Url("/hidden"), BaseVisibility = BaseVisibility.Hidden };
		Overlays.AddOrUpdateOverlay(overlay);
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Disabled", Url = Server.Url("/disabled"), BaseVisibility = BaseVisibility.Disabled });
		Overlays.SyncNow();
		WaitUntil(() => Server.Hits("/hidden") == 1, "the page is loaded in the background");

		// Only appears, the page stays the same
		overlay.BaseVisibility = BaseVisibility.Visible;
		Overlays.AddOrUpdateOverlay(overlay);
		Run(1);
		Assert.Equal(1, Server.Hits("/hidden"));
		Assert.Equal(0, Server.Hits("/disabled"));
	}

	[RendererFact]
	public void HiddenOverlaysSurviveARendererCrash()
	{
		OverlayConfiguration overlay = new() { Name = "Hidden", Url = Server.Url("/hidden") };
		Overlays.AddOrUpdateOverlay(overlay);
		WaitUntil(() => Server.Hits("/hidden") == 1, "the page is open");
		overlay.BaseVisibility = BaseVisibility.Hidden;
		Overlays.AddOrUpdateOverlay(overlay);
		Run(0.5);

		Fixture.RenderProcess.Process.Kill(true);

		WaitUntil(() => Server.Hits("/hidden") == 2, "the page is back", 25);
	}

	/// <summary>
	/// With the multi-monitor windows of Dalamud all positions are relative to the desktop instead of the game.
	/// </summary>
	[RendererTheory]
	[InlineData(ScreenPositionMode.TopLeft, 0, 0)]
	[InlineData(ScreenPositionMode.Center, 400, 250)]
	[InlineData(ScreenPositionMode.BottomRight, 800, 500)]
	public void FixedPositionsAreRelativeToTheGame(ScreenPositionMode mode, float x, float y)
	{
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Fixed", PositionMode = mode, PositionWidth = 50, PositionHeight = 50 });
		OverlayWindow window = WindowSystem.Windows.OfType<OverlayWindow>().Single();
		ImGuiViewportPtr viewport = ImGui.GetMainViewport();
		Vector2 gamePosition = viewport.Pos;

		foreach (Vector2 position in new[] { Vector2.Zero, new Vector2(1920, 100) })
		{
			viewport.Pos = position;
			window.PreDraw();
			window.PostDraw();
			viewport.Pos = gamePosition;

			Assert.Equal(position + new Vector2(x, y), window.Position);
		}
	}

	/// <summary>
	/// For the preview in the settings.
	/// </summary>
	[RendererFact]
	public void PositionOfTheWindowIsKnown()
	{
		_isPlacedByImGui = true;
		OverlayConfiguration overlay = new() { Name = "System" };
		Overlays.AddOrUpdateOverlay(overlay);
		Vector2 screen = ImGui.GetMainViewport().Size;
		(Vector2, Vector2) expected = (new Vector2(60, 60) / screen * 100, new Vector2(640, 480) / screen * 100);
		Assert.Equal(expected, Overlays.GetBounds(overlay.Guid));

		Run(0.05);

		Assert.Equal(expected, Overlays.GetBounds(overlay.Guid));
	}

	[RendererFact]
	public void SavedPositionIsKnownBeforeTheWindowWasVisible()
	{
		_isPlacedByImGui = true;
		OverlayConfiguration overlay = new() { Name = "System", BaseVisibility = BaseVisibility.Disabled };
		ImGui.LoadIniSettingsFromMemory($"[Window][###{overlay.Guid}]\nPos=200,100\nSize=300,150\nCollapsed=0\n\n");
		Overlays.AddOrUpdateOverlay(overlay);
		Run(0.05);

		Vector2 screen = ImGui.GetMainViewport().Size;
		(Vector2, Vector2) expected = (new Vector2(200, 100) / screen * 100, new Vector2(300, 150) / screen * 100);
		Assert.Equal(expected, Overlays.GetBounds(overlay.Guid));

		overlay.BaseVisibility = BaseVisibility.Visible;
		Overlays.AddOrUpdateOverlay(overlay);
		Run(0.05);
		Assert.Equal(expected, Overlays.GetBounds(overlay.Guid));
	}

	[RendererFact]
	public void CustomJsRunsOncePerPage()
	{
		Server.Page("/js", """
			<script>
			setTimeout(() => { document.body.append(Object.assign(document.createElement('iframe'), { src: '/frame' })); }, 500);
			setTimeout(() => { history.pushState({}, '', '/js/inside'); setTimeout(() => fetch('/done'), 500); }, 1000);
			</script>
			""");
		OverlayConfiguration overlay = new() { Name = "Js", Url = Server.Url("/js"), CustomJs = "fetch('/custom')" };
		Overlays.AddOrUpdateOverlay(overlay);

		WaitUntil(() => Server.Hits("/done") == 1, "the page has changed");
		Assert.Equal((1, 1), (Server.Hits("/frame"), Server.Hits("/custom")));

		Overlays.NavigateOverlay(overlay.Guid, Server.Url("/other"));
		WaitUntil(() => Server.Hits("/custom") == 2, "it runs on the next page as well");
	}

	[RendererFact]
	public void OnlyConfiguredOverlaysAreCounted()
	{
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Visible" });
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Hidden", BaseVisibility = BaseVisibility.Hidden });
		Overlays.AddOrUpdateOverlay(new OverlayConfiguration { Name = "Disabled", BaseVisibility = BaseVisibility.Disabled });
		Overlays.AddBrowserTab(new OverlayConfiguration { Name = "Browser Tab", BaseVisibility = BaseVisibility.Hidden }, null);

		Assert.Equal((3, 2, 1), (Overlays.GetOverlayCount(), Overlays.GetEnabledCount(), Overlays.GetVisibleCount()));
	}

	// Dalamud's window system needs services of a running game, this is the relevant part of it
	protected override void Draw()
	{
		foreach (OverlayWindow window in WindowSystem.Windows.OfType<OverlayWindow>())
		{
			if (!window.DrawConditions()) continue;

			window.PreDraw();
			if (_isPlacedByImGui)
			{
				ImGui.SetNextWindowSize(window.Size!.Value, window.SizeCondition);
			}
			else
			{
				ImGui.SetNextWindowPos(ContentPos);
				ImGui.SetNextWindowSize(new Vector2(640, 480));
			}

			if (ImGui.Begin(window.WindowName, window.Flags)) window.Draw();
			ImGui.End();
			window.PostDraw();
		}
	}
}
