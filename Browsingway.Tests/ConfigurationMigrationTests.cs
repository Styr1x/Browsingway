using Browsingway.Services;

namespace Browsingway.Tests;

public class ConfigurationMigrationTests
{
	private static readonly bool[] _bools = [false, true];

	/// <summary>
	/// Every combination of the old settings has to behave exactly like it did in 1.x, in every game state.
	/// </summary>
	[Fact]
	public void MigratedOverlaysBehaveLikeBefore()
	{
		foreach (bool disabled in _bools)
		foreach (bool hidden in _bools)
		foreach (bool actOptimizations in _bools)
		foreach (bool hideOutOfCombat in _bools)
		foreach (bool hideInPvP in _bools)
		foreach (int hideDelay in new[] { 0, 3, 30 })
		{
			InlayConfiguration inlay = new()
			{
				Disabled = disabled, Hidden = hidden, ActOptimizations = actOptimizations,
				HideOutOfCombat = hideOutOfCombat, HideInPvP = hideInPvP, HideDelay = hideDelay
			};
			OverlayConfiguration overlay = Migrate(inlay);

			foreach (bool act in _bools)
			foreach (bool combat in _bools)
			foreach (bool pvp in _bools)
			foreach (int seconds in new[] { 0, 2, 4, 10, 60 })
			{
				GameEnvironment environment = new()
				{
					IsActAvailable = act, IsInCombat = combat, IsInPvP = pvp,
					SecondsSinceActChanged = seconds, SecondsSinceCombatChanged = seconds, SecondsSincePvPChanged = seconds
				};
				BaseVisibility actual = VisibilityEvaluator.ComputeVisibility(overlay.BaseVisibility, overlay.VisibilityRules, environment);

				Assert.True(OldVisibility(inlay, environment) == actual,
					$"disabled={disabled} hidden={hidden} act={actOptimizations} combat={hideOutOfCombat} pvp={hideInPvP} delay={hideDelay} is {actual} in {environment}");
			}
		}
	}

	private static BaseVisibility OldVisibility(InlayConfiguration inlay, GameEnvironment environment)
	{
		if (inlay.Disabled || (inlay.ActOptimizations && !environment.IsActAvailable))
			return BaseVisibility.Disabled;

		bool hiddenByCombat = inlay.HideOutOfCombat && !environment.IsInCombat && environment.SecondsSinceCombatChanged >= inlay.HideDelay;
		bool hiddenByPvP = inlay.HideInPvP && environment.IsInPvP;
		return inlay.Hidden || hiddenByCombat || hiddenByPvP ? BaseVisibility.Hidden : BaseVisibility.Visible;
	}

	/// <summary>
	/// The user may want to use the overlay again later.
	/// </summary>
	[Fact]
	public void DisabledOverlaysKeepTheirRules()
	{
		OverlayConfiguration overlay = Migrate(new InlayConfiguration { Disabled = true, HideOutOfCombat = true, HideInPvP = true, ActOptimizations = true });

		Assert.Equal(3, overlay.VisibilityRules.Count);
		Assert.All(overlay.VisibilityRules, rule => Assert.True(rule.Enabled));
	}

	[Fact]
	public void OverlaySettingsAreKept()
	{
		InlayConfiguration inlay = new()
		{
			Guid = Guid.NewGuid(), Name = "Name", Url = "https://example.com", Zoom = 120, Opacity = 80, Framerate = 30,
			Locked = true, Muted = true, TypeThrough = true, ClickThrough = true, Fullscreen = true, CustomCss = "body {}"
		};

		OverlayConfiguration overlay = Migrate(inlay);

		Assert.Equal(inlay.Guid, overlay.Guid);
		Assert.Equal(inlay.Name, overlay.Name);
		Assert.Equal(inlay.Url, overlay.Url);
		Assert.Equal(inlay.Zoom, overlay.Zoom);
		Assert.Equal(inlay.Opacity, overlay.Opacity);
		Assert.Equal(inlay.Framerate, overlay.Framerate);
		Assert.Equal(inlay.CustomCss, overlay.CustomCss);
		Assert.True(overlay is { Locked: true, Muted: true, TypeThrough: true, ClickThrough: true });
		Assert.Equal(ScreenPositionMode.Fullscreen, overlay.PositionMode);
	}

	[Fact]
	public void MigrationRunsOnlyOnce()
	{
		Configuration config = new() { Inlays = { new InlayConfiguration() } };

		Assert.True(config.Migrate());
		Assert.False(config.Migrate());
		Assert.Empty(config.Inlays);
		Assert.Single(config.Overlays);
	}

	[Fact]
	public void OverlaysKeepTheirStorage()
	{
		// It had the name of the overlay in 1.x
		Assert.Equal("My DPS", Migrate(new InlayConfiguration { Name = "My DPS" }).StorageName);
	}

	[Theory]
	[InlineData("")]
	[InlineData("a/b")]
	[InlineData("DPS: mine")]
	[InlineData("browser tab")]
	[InlineData(".plugin-Other")]
	public void OverlaysNeverUseTheStorageOfSomethingElse(string name)
	{
		Assert.Equal(32, Migrate(new InlayConfiguration { Name = name }).StorageName.Length);
	}

	private static OverlayConfiguration Migrate(InlayConfiguration inlay)
	{
		Configuration config = new() { Inlays = { inlay } };
		config.Migrate();
		return Assert.Single(config.Overlays);
	}
}
