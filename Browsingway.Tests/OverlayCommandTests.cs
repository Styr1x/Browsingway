using Browsingway.Commands;

namespace Browsingway.Tests;

public sealed class OverlayCommandTests(RendererFixture fixture) : UiTest(fixture)
{
	protected override System.Numerics.Vector2 ContentPos => default;

	/// <summary>
	/// Macros from 1.x.
	/// </summary>
	[RendererTheory]
	[InlineData("hidden on", BaseVisibility.Visible, BaseVisibility.Hidden)]
	[InlineData("hidden off", BaseVisibility.Hidden, BaseVisibility.Visible)]
	[InlineData("hidden toggle", BaseVisibility.Visible, BaseVisibility.Hidden)]
	[InlineData("hidden toggle", BaseVisibility.Hidden, BaseVisibility.Visible)]
	[InlineData("hidden off", BaseVisibility.Disabled, BaseVisibility.Disabled)]
	[InlineData("disabled on", BaseVisibility.Visible, BaseVisibility.Disabled)]
	[InlineData("disabled off", BaseVisibility.Disabled, BaseVisibility.Visible)]
	[InlineData("disabled off", BaseVisibility.Hidden, BaseVisibility.Hidden)]
	[InlineData("disabled toggle", BaseVisibility.Hidden, BaseVisibility.Disabled)]
	[InlineData("visibility hidden", BaseVisibility.Disabled, BaseVisibility.Hidden)]
	public void VisibilityCanBeChanged(string command, BaseVisibility before, BaseVisibility after)
	{
		OverlayConfiguration overlay = new() { Name = "My DPS", BaseVisibility = before };
		Config.Overlays.Add(overlay);

		CreateHandler().Handle($"mydps {command}");

		Assert.Equal(after, overlay.BaseVisibility);
	}

	[RendererTheory]
	[InlineData("hidden maybe")]
	[InlineData("visibility on")]
	[InlineData("act on")]
	public void InvalidCommandsChangeNothing(string command)
	{
		List<string> log = [];
		Dalamud.LogWritten += log.Add;
		OverlayConfiguration overlay = new() { Name = "DPS" };
		Config.Overlays.Add(overlay);

		CreateHandler(_ => Assert.Fail("Saved")).Handle($"DPS {command}");

		Assert.Equal(BaseVisibility.Visible, overlay.BaseVisibility);
		Assert.Single(log, l => l.StartsWith("[CHAT ERROR]"));
	}

	[RendererFact]
	public void HidingDoesntReloadThePage()
	{
		OverlayConfiguration overlay = new() { Name = "DPS", Url = Server.Url("/dps") };
		Config.Overlays.Add(overlay);
		OverlayCommandHandler commands = CreateHandler(_ => Overlays.ReloadAllFromConfig(Config, false));
		Overlays.ReloadAllFromConfig(Config, false);
		Overlays.SetOverlaySize(overlay.Guid, new System.Numerics.Vector2(300, 200));
		WaitUntil(() => Server.Hits("/dps") == 1, "the page is open");
		Run(0.5);

		foreach (string command in new[] { "visibility hidden", "visibility visible", "hidden toggle", "hidden toggle" })
		{
			commands.Handle($"DPS {command}");
			Run(0.4);
		}

		Assert.Equal(1, Server.Hits("/dps"));

		commands.Handle("DPS reload");
		WaitUntil(() => Server.Hits("/dps") == 2, "the page is reloaded");
	}

	private OverlayCommandHandler CreateHandler(Action<OverlayConfiguration>? save = null) => new(Dalamud.Services, Overlays, () => Config, save ?? (_ => { }));

	protected override void Draw()
	{
	}
}
