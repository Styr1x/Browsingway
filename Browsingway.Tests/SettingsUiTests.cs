using Browsingway.Common.Ipc;
using Browsingway.Dev.Support;
using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Browsingway.UI.Windows.SettingsTabs;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using System.Numerics;

namespace Browsingway.Tests;

/// <summary>
/// Draws the settings with a real ImGui context, but without a renderer.
/// </summary>
[Collection(UiCollection.Name)]
public sealed class SettingsUiTests : IDisposable
{
	private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("BrowsingwayTests");
	private readonly RenderProcessManager _renderProcess;
	private readonly GameEnvTracker _environment;
	private readonly OverlayManager _overlays;
	private readonly Configuration _config = new() { Version = 1, Overlays = { new OverlayConfiguration { Name = "Overlay" } } };
	private readonly OverlaySettingsTab _tab;

	// The fixture creates the ImGui context
	public SettingsUiTests(RendererFixture fixture)
	{
		ServiceContainer services = fixture.Dalamud.Services;
		_renderProcess = new RenderProcessManager(services, Random.Shared.Next(), _directory.FullName, _directory.FullName,
			new DependencyManager(services, DevPaths.PluginDir, DevPaths.InstalledConfigDir), 0);
		_environment = new GameEnvTracker(services, new ActManager(services));
		_overlays = new OverlayManager(services, _renderProcess, _directory.FullName, new WindowSystem("Settings"), _environment, new AllowedSites(_config, () => { }));
		_tab = new OverlaySettingsTab(_config, _overlays, () => false, null);
	}

	public void Dispose()
	{
		_overlays.Dispose();
		_environment.Dispose();
		_renderProcess.Dispose();
		_directory.Delete(true);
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
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true);
		for (int i = 0; i < 3; i++) Frame(general.Draw);

		Assert.False(general.IsDirty());
	}

	[Fact]
	public void FrameTransportIsSaved()
	{
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true);

		general._frameTransport = FrameTransportSetting.SharedMemory;
		Assert.True(general.IsDirty());
		general.ApplyChanges();

		Assert.Equal(FrameTransportSetting.SharedMemory, _config.FrameTransport);
		Assert.False(general.IsDirty());
	}

	[Fact]
	public void HelpTellsWhatAutomaticUses()
	{
		FrameTransport? transport = null;
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true, () => transport);
		Assert.Contains("as soon as the render process has started", general.GetTransportHelp());

		transport = FrameTransport.SharedTexture;
		Assert.Contains("currently uses: shared textures", general.GetTransportHelp());
		transport = FrameTransport.SharedMemory;
		Assert.Contains("currently uses: shared memory", general.GetTransportHelp());

		// Only "Automatic" has to decide
		general._frameTransport = FrameTransportSetting.SharedMemory;
		Assert.DoesNotContain("currently uses", general.GetTransportHelp());
	}

	[Fact]
	public void EnablingChatLinksNeedsAConfirmation()
	{
		_config.OpenLinksFromChat = false;
		GeneralSettingsTab general = new(_config, new PluginPermissions(_config, () => { }), _ => true);

		ClickChatLinks(general);
		ImGuiWindowPtr warning = ImGuiP.FindWindowByName("Open links from chat?");
		Assert.True(!warning.IsNull && warning.Active);
		Assert.False(general._openLinksFromChat);
		Assert.False(general.IsDirty());

		// The recommended button is the first one
		Click(warning.Pos + new Vector2(30, warning.Size.Y - 18), general.Draw);
		Assert.True(general._openLinksFromChat);
		Assert.True(general._onlyAllowedSites);

		general.ApplyChanges();
		Assert.True(_config.OpenLinksFromChat);
		Assert.True(_config.OnlyAllowedSites);

		// No questions when turning it off
		ClickChatLinks(general);
		Assert.False(general._openLinksFromChat);
	}

	/// <summary>
	/// Finds the checkbox by its tooltip, it is the second one after the start page.
	/// </summary>
	private static void ClickChatLinks(GeneralSettingsTab general)
	{
		int tooltips = 0;
		bool wasActive = false;
		for (int y = 24; y < 600; y += 3)
		{
			ImGui.GetIO().AddMousePosEvent(45, y);
			bool isActive = false;
			Frame(() =>
			{
				general.Draw();
				ImGuiWindowPtr tooltip = ImGuiP.FindWindowByName("##Tooltip_00");
				isActive = !tooltip.IsNull && tooltip.Active;
			});
			if (isActive && !wasActive && ++tooltips == 2)
			{
				Click(new Vector2(45, y + 3), general.Draw);
				return;
			}

			wasActive = isActive;
		}

		Assert.Fail("Checkbox not found");
	}

	private static void Click(Vector2 position, Action draw)
	{
		ImGuiIOPtr io = ImGui.GetIO();
		io.AddMousePosEvent(position.X, position.Y);
		Frame(draw);
		Frame(draw);
		io.AddMouseButtonEvent(0, true);
		Frame(draw);
		Frame(draw);
		io.AddMouseButtonEvent(0, false);
		for (int i = 0; i < 3; i++) Frame(draw);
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
