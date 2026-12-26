using Browsingway.UI.Windows.SettingsTabs;
using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace Browsingway.Tests;

/// <summary>
/// Draws the settings with a real ImGui context, but without a renderer.
/// </summary>
[Collection(UiCollection.Name)]
public class SettingsUiTests
{
	private readonly Configuration _config = new() { Version = 1, Overlays = { new OverlayConfiguration { Name = "Overlay" } } };
	private readonly OverlaySettingsTab _tab;

	// The fixture creates the ImGui context
	public SettingsUiTests(RendererFixture _)
	{
		_tab = new OverlaySettingsTab(_config, null!, () => false, null);
	}

	[Fact]
	public void PlusAddsAndSelectsAnOverlay()
	{
		Frames(3);
		ClickPlus();
		Frames(4);

		Assert.Equal(2, _tab.EditStates.Count);
		Assert.Equal(_tab.EditStates[1].Guid, _tab.SelectedOverlayGuid);
		Assert.True(_tab.IsDirty());
		Assert.Single(_config.Overlays);
	}

	[Fact]
	public void RenamingKeepsTheTabSelected()
	{
		Frames(3);
		ClickPlus();
		Frames(4);

		_tab.EditStates[1].Name = "Renamed";
		Frames(4);

		Assert.Equal(_tab.EditStates[1].Guid, _tab.SelectedOverlayGuid);
	}

	[Fact]
	public void GeneralTabStaysCleanWhenDrawn()
	{
		GeneralSettingsTab general = new(_config);
		for (int i = 0; i < 3; i++) Frame(general.Draw);

		Assert.False(general.IsDirty());
	}

	private void ClickPlus()
	{
		ImGuiIOPtr io = ImGui.GetIO();

		// The button is the only thing with a tooltip in the row of the tab bar
		for (int y = 24; y < 60; y += 3)
		for (int x = 20; x < 500; x += 4)
		{
			io.AddMousePosEvent(x, y);
			bool found = false;
			Frame(() =>
			{
				_tab.Draw();
				ImGuiWindowPtr tooltip = ImGuiP.FindWindowByName("##Tooltip_00");
				found = !tooltip.IsNull && tooltip.Active;
			});
			if (!found) continue;

			io.AddMouseButtonEvent(0, true);
			Frames(2);
			io.AddMouseButtonEvent(0, false);
			Frames(1);
			io.AddMousePosEvent(1500, 900);
			return;
		}

		Assert.Fail("Add button not found");
	}

	private void Frames(int count)
	{
		for (int i = 0; i < count; i++) Frame(_tab.Draw);
	}

	private static void Frame(Action draw)
	{
		ImGui.NewFrame();
		ImGui.SetNextWindowPos(Vector2.Zero);
		ImGui.SetNextWindowSize(new Vector2(900, 700));
		ImGui.Begin("Settings test");
		draw();
		ImGui.End();
		ImGui.EndFrame();
	}
}
