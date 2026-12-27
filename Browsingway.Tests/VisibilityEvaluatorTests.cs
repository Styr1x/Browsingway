using Browsingway.Services;

namespace Browsingway.Tests;

public class VisibilityEvaluatorTests
{
	private static readonly VisibilityRule _disableWithoutAct = new() { Negated = true, Trigger = VisibilityTrigger.ActAvailable, Action = VisibilityAction.Disable };
	private static readonly VisibilityRule _enableWithAct = new() { Trigger = VisibilityTrigger.ActAvailable, Action = VisibilityAction.Enable };
	private static readonly VisibilityRule _hideOutOfCombat = new() { Negated = true, Trigger = VisibilityTrigger.InCombat, Action = VisibilityAction.Hide };

	[Theory]
	[InlineData(VisibilityAction.Show, BaseVisibility.Visible, BaseVisibility.Visible, BaseVisibility.Visible)]
	[InlineData(VisibilityAction.Hide, BaseVisibility.Hidden, BaseVisibility.Hidden, BaseVisibility.Disabled)]
	[InlineData(VisibilityAction.Enable, BaseVisibility.Visible, BaseVisibility.Hidden, BaseVisibility.Visible)]
	[InlineData(VisibilityAction.Disable, BaseVisibility.Disabled, BaseVisibility.Disabled, BaseVisibility.Disabled)]
	public void ActionsDependOnTheState(VisibilityAction action, BaseVisibility fromVisible, BaseVisibility fromHidden, BaseVisibility fromDisabled)
	{
		VisibilityRule rule = new() { Trigger = VisibilityTrigger.InCombat, Action = action };
		GameEnvironment environment = new() { IsInCombat = true };

		Assert.Equal(fromVisible, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Visible, [rule], environment));
		Assert.Equal(fromHidden, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Hidden, [rule], environment));
		Assert.Equal(fromDisabled, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Disabled, [rule], environment));
	}

	/// <summary>
	/// Only with ACT, and only visible in combat: the usual overlay.
	/// </summary>
	[Theory]
	[InlineData(false, false, BaseVisibility.Disabled)]
	[InlineData(false, true, BaseVisibility.Disabled)]
	[InlineData(true, false, BaseVisibility.Hidden)]
	[InlineData(true, true, BaseVisibility.Visible)]
	public void ActOverlaysOnlyRunWithAct(bool isActAvailable, bool isInCombat, BaseVisibility expected)
	{
		GameEnvironment environment = new() { IsActAvailable = isActAvailable, IsInCombat = isInCombat };

		// The order doesn't matter here
		Assert.Equal(expected, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Visible, [_hideOutOfCombat, _disableWithoutAct], environment));
		Assert.Equal(expected, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Visible, [_disableWithoutAct, _hideOutOfCombat], environment));

		// Has to be enabled before it can be hidden
		Assert.Equal(expected, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Disabled, [_enableWithAct, _hideOutOfCombat], environment));
	}

	[Fact]
	public void EnablingAfterHidingShowsTheOverlay()
	{
		GameEnvironment environment = new() { IsActAvailable = true, IsInCombat = false };

		Assert.Equal(BaseVisibility.Visible, VisibilityEvaluator.ComputeVisibility(BaseVisibility.Disabled, [_hideOutOfCombat, _enableWithAct], environment));
	}
}
