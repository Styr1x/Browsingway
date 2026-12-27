extern alias sample;
using Browsingway.Dev.Support;
using Browsingway.Services;
using Browsingway.Services.PluginIpc;
using Browsingway.UI.Windows.SettingsTabs;
using Dalamud.Bindings.ImGui;
using Dalamud.Plugin;
using SamplePlugin = sample::Browsingway.SamplePlugin.Plugin;
using System.Numerics;
using System.Text.Json.Nodes;

namespace Browsingway.Tests;

/// <summary>
/// Another plugin from the first start until it is unloaded.
/// </summary>
public sealed class SamplePluginTests : PluginIpcTestBase
{
	private const string _sampleName = "Browsingway.SamplePlugin";

	private SamplePlugin? _sample;

	public SamplePluginTests(RendererFixture fixture) : base(fixture)
	{
		DalamudServices.Provide();
		Server.Page("/website", "<body style='background: white'>website");
		Load();
		Ipc.Start();
	}

	protected override void DisposeWindow()
	{
		_sample?.Dispose();
		base.DisposeWindow();
	}

	[RendererFact]
	public void TheQuestionAppearsWhenTheSampleIsOpened()
	{
		Run(0.3);
		Assert.Null(Permissions.NextQuestion);
		Assert.Empty(WebContents.All);

		Open();

		Assert.Equal("Browsingway Sample", Permissions.NextQuestion?.Name);
		Assert.All(WebContents.All, p => Assert.Equal(_sampleName, p.Owner));
		AllowSample();
		WaitUntil(() => ClicksInPage() == "0", "the interface shows the state of the plugin");
	}

	[RendererFact]
	public void PageAndPluginKeepEachOtherUpToDate()
	{
		OpenAndAllow();

		for (int i = 0; i < 3; i++) Interface.ExecuteJs("document.getElementById('click').click()");

		// The page sends a click, the plugin counts and sends the result back
		WaitUntil(() => ClicksInPage() == "3", "the page shows the clicks the plugin has counted");
	}

	[RendererFact]
	public void EveryExampleWorks()
	{
		OpenAndAllow();

		// Only the page of the selected tab is painted
		SelectTab(1);
		WaitUntil(() => GetInPage("document.visibilityState") == "visible", "the interface is painted");
		SelectTab(0);
		WaitUntil(() => GetInPage("document.visibilityState") == "hidden", "the interface is not painted anymore");

		// The first element is the checkbox for the clock
		SelectTab(2);
		int count = WebContents.All.Count;
		ClickDownUntil(() => WebContents.All.Count > count);
		PluginWebContent clock = WebContents.All.Last();
		WaitUntil(() => clock.GetTexture() != null, "the clock is painted");

		// Shows the window, changes all options on the way to the button and suggests an overlay
		SelectTab(3);
		count = WebContents.All.Count;
		ClickDownUntil(() => WebContents.All.Count > count);
		PluginWebContent window = WebContents.All.Last();
		Assert.True(window.Options.Window is { Visible: true, Locked: false, Placement: WindowPlacement.Free });
		Assert.NotNull(window.Window);
		ClickDownUntil(() => Suggestions.Count > 0, startAt: _lastClickY + ImGui.GetFrameHeightWithSpacing());
		Assert.Equal((true, true, WindowPlacement.Anchored), (window.Options.Window.Locked, window.Options.Window.ClickThrough, window.Options.Window.Placement));
		Assert.Equal("Browsingway Sample", Suggestions[0].Plugin);
	}

	[RendererFact]
	public void NothingIsLeftAfterUnloading()
	{
		OpenAndAllow();
		SelectTab(3);
		int count = WebContents.All.Count;
		ClickDownUntil(() => WebContents.All.Count > count);
		Assert.NotEmpty(WindowSystem.Windows);

		Unload();

		Assert.Empty(WebContents.All);
		Assert.Empty(WindowSystem.Windows);
		Assert.False(Dalamud.RunCommand("/bwsample"));
		Assert.Equal([], Dalamud.Ipc.GetSubscribedChannels(_sampleName));

		// The answer of the user is still valid after an update
		Load();
		Open();
		Assert.Null(Permissions.NextQuestion);
		WaitUntil(() => ClicksInPage() == "0", "the interface is back");
	}

	[RendererFact]
	public void UnloadingWhileTheQuestionIsOpenWithdrawsIt()
	{
		Open();
		Assert.NotNull(Permissions.NextQuestion);

		Unload();

		Assert.Null(Permissions.NextQuestion);
		Assert.Empty(Config.PluginPermissions);
	}

	[RendererFact]
	public void TheAnswerCanBeChangedInTheSettings()
	{
		OpenAndAllow();
		GeneralSettingsTab settings = new(Config, Permissions, _ => true);

		settings._pluginPermissions[_sampleName] = false;
		Run(0.1);
		Assert.NotEmpty(WebContents.All);
		settings.ApplyChanges();
		Run(0.1);
		Assert.Empty(WebContents.All);

		settings._pluginPermissions[_sampleName] = true;
		settings.ApplyChanges();
		UseLocalWebsite();
		WaitUntil(() => ClicksInPage() == "0", "the interface is back");
	}

	[RendererFact]
	public void TheSampleSurvivesARestartOfBrowsingway()
	{
		OpenAndAllow();
		Interface.ExecuteJs("document.getElementById('click').click()");
		WaitUntil(() => ClicksInPage() == "1", "the click is counted");

		Ipc.Dispose();
		WebContents.RemoveAll(_sampleName);
		Run(0.3);
		Assert.Empty(WebContents.All);

		Ipc = CreateService();
		Ipc.Start();
		UseLocalWebsite();
		WaitUntil(() => ClicksInPage() == "1", "the interface is back and knows the clicks");
	}

	#region Helpers

	private PluginWebContent Interface => WebContents.All.Single(p => p.Options.Folder != null);
	private float _lastClickY;

	private void Load() => _sample = new SamplePlugin(Dalamud.CreatePluginInterface(_sampleName, "Browsingway Sample", DevPaths.SampleDir), Dalamud.Services.Framework,
		Dalamud.Services.PluginLog, Dalamud.Services.CommandManager);

	private void Unload()
	{
		_sample!.Dispose();
		_sample = null;
		Dalamud.ReportPluginChange(PluginListInvalidationKind.Unloaded, _sampleName);
		Run(0.1);
	}

	private void Open()
	{
		Assert.True(Dalamud.RunCommand("/bwsample"));
		Run(0.1);
		UseLocalWebsite();
	}

	private void OpenAndAllow()
	{
		Open();
		AllowSample();
		WaitUntil(() => ClicksInPage() == "0", "the interface is loaded");
	}

	private void AllowSample() => Permissions.Set(new CallingPlugin(_sampleName, "Browsingway Sample"), true);

	/// <summary>
	/// Tests should not depend on the internet. Changes are sent with a delay, so the original address is never opened.
	/// </summary>
	private void UseLocalWebsite()
	{
		WaitUntil(() => WebContents.All.Any(p => p.Options.Url != null), "the website is created");
		PluginWebContent webContent = WebContents.All.Single(p => p.Options.Url != null);
		WebContents.Update(webContent, webContent.Options with { Url = Server.Url("/website") });
	}

	private string? ClicksInPage() => GetInPage("document.getElementById('clicks')?.textContent");

	private string? GetInPage(string js)
	{
		string? result = null;
		void OnEvent(JsonObject data)
		{
			if (data["message"] is JsonObject message && message["test"] is { } value) result = value.ToString();
		}

		PluginWebContent webContent = Interface;
		webContent.EventRaised += OnEvent;
		webContent.ExecuteJs($"browsingway.postMessage({{ test: String({js}) }})");
		Run(0.1);
		webContent.EventRaised -= OnEvent;
		return result;
	}

	private static ImGuiWindowPtr Window => ImGuiP.FindWindowByName("Browsingway Sample###BrowsingwaySample");

	private unsafe void SelectTab(int index)
	{
		// The only tab bar in the window
		ImGuiTabBarPtr tabs = default;
		ImGuiContextPtr context = ImGui.GetCurrentContext();
		for (int i = 0; i < context.TabBars.Buf.Size; i++)
		{
			ImGuiTabBar* tabBar = (ImGuiTabBar*)context.TabBars.Buf.Data + i;
			if (tabBar->Tabs.Size == 4 && tabBar->CurrFrameVisible >= context.FrameCount - 1) tabs = tabBar;
		}

		Assert.False(tabs.IsNull);
		ImGuiTabItem tab = tabs.Tabs[index];
		ClickAt(new Vector2(tabs.BarRect.Min.X + tab.Offset + tab.Width / 2, (tabs.BarRect.Min.Y + tabs.BarRect.Max.Y) / 2));
		_lastClickY = tabs.BarRect.Max.Y;
	}

	/// <summary>
	/// Clicks along the left side of the window until something has happened.
	/// </summary>
	private void ClickDownUntil(Func<bool> condition, float? startAt = null)
	{
		float bottom = Window.Pos.Y + Window.Size.Y - 20;
		for (_lastClickY = startAt ?? _lastClickY + 10; _lastClickY < bottom; _lastClickY += ImGui.GetFrameHeightWithSpacing())
		{
			ClickAt(new Vector2(Window.Pos.X + 16, _lastClickY));
			if (condition()) return;
		}

		Assert.Fail("Nothing happened");
	}

	private void ClickAt(Vector2 position)
	{
		ImGui.GetIO().AddMousePosEvent(position.X, position.Y);
		Click();
		Run(0.05);
	}

	protected override void Draw()
	{
		Fake.Raise(Dalamud.UiBuilder, "Draw");
		DrawWebContentWindows();
	}

	#endregion
}