using BrowsingwayApi;
using Dalamud.Bindings.ImGui;

namespace Browsingway.SamplePlugin.Examples;

/// <summary>
/// Without any drawing: Browsingway shows the page in its own window, like the overlays of the user.
/// </summary>
internal sealed class WindowExample(BrowsingwayClient client) : IExample
{
	private const string _html =
		"""
		<style>
			body { margin: 0; height: 100vh; display: flex; align-items: center; justify-content: center; font: 20px sans-serif; color: white; background: rgba(30, 60, 40, 0.8); }
		</style>
		This window belongs to Browsingway
		""";

	private readonly PageWindowOptions _window = new() { Visible = false, X = 100, Y = 650, Width = 420, Height = 140, Opacity = 100, Placement = PageWindowPlacement.Free };
	private BrowsingwayPage? _page;

	public string Name => "Window";
	public string Description => "Browsingway can also manage the window. The options are the same as for the overlays in its settings.";

	public void Draw()
	{
		bool isVisible = _window.Visible == true;
		bool isLocked = _window.Locked == true;
		bool isClickThrough = _window.ClickThrough == true;
		bool isAnchored = _window.Placement == PageWindowPlacement.Anchored;
		float opacity = _window.Opacity ?? 100;

		bool hasChanged = ImGui.Checkbox("Visible", ref isVisible);
		hasChanged |= ImGui.Checkbox("Locked", ref isLocked);
		hasChanged |= ImGui.Checkbox("Click through", ref isClickThrough);
		bool hasMoved = ImGui.Checkbox("Always at the bottom of the screen", ref isAnchored);
		ImGui.SetNextItemWidth(200);
		hasChanged |= ImGui.SliderFloat("Opacity", ref opacity, 0, 100, "%.0f%%");

		if (hasMoved)
		{
			// Position and size are in percent of the screen if the window is anchored, otherwise in pixels
			_window.Placement = isAnchored ? PageWindowPlacement.Anchored : PageWindowPlacement.Free;
			_window.Anchor = PageWindowAnchor.Bottom;
			_window.X = isAnchored ? 0 : 100;
			_window.Y = isAnchored ? 0 : 650;
			_window.Width = isAnchored ? 30 : 420;
			_window.Height = isAnchored ? 10 : 140;
		}

		if (hasChanged || hasMoved)
		{
			_window.Visible = isVisible;
			_window.Locked = isLocked;
			_window.ClickThrough = isClickThrough;
			_window.Opacity = opacity;

			// With a name the window appears at the same place the next time
			_page ??= client.CreatePage(new PageOptions { Name = "Sample", Html = _html, Window = _window });
			_page.Update(new PageOptions { Window = _window });
		}

		ImGui.Separator();
		ImGui.TextWrapped("Plugins can also suggest a permanent overlay. It belongs to the user, who decides whether to keep it.");
		if (ImGui.Button("Suggest an overlay"))
		{
			client.SuggestOverlay(new OverlaySuggestion
			{
				Name = "Clock",
				Url = "https://time.is",
				Window = new PageWindowOptions { Placement = PageWindowPlacement.Anchored, Anchor = PageWindowAnchor.TopRight, Width = 25, Height = 25 },
				VisibilityRules = [new OverlayVisibilityRule { Trigger = OverlayTrigger.InCombat, Action = OverlayAction.Hide }]
			});
		}
	}
}