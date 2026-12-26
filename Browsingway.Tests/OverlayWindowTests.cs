using Browsingway.UI.Windows;
using Dalamud.Bindings.ImGui;
using System.Numerics;
using TerraFX.Interop.Windows;

namespace Browsingway.Tests;

public sealed class OverlayWindowTests(RendererFixture fixture) : UiTest(fixture)
{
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

	// Dalamud's window system needs services of a running game, this is the relevant part of it
	protected override void Draw()
	{
		foreach (OverlayWindow window in WindowSystem.Windows.OfType<OverlayWindow>())
		{
			if (!window.DrawConditions()) continue;

			window.PreDraw();
			ImGui.SetNextWindowPos(ContentPos);
			ImGui.SetNextWindowSize(new Vector2(640, 480));
			if (ImGui.Begin(window.WindowName, window.Flags)) window.Draw();
			ImGui.End();
			window.PostDraw();
		}
	}
}
