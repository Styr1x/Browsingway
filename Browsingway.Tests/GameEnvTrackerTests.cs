using Browsingway.Dev.Support;
using Browsingway.Services;
using Dalamud.Game.ClientState.Conditions;

namespace Browsingway.Tests;

/// <summary>
/// From the state of the game to the visibility of an overlay.
/// </summary>
public class GameEnvTrackerTests
{
	private readonly FakeDalamud _dalamud = new() { IsLoggedIn = false };

	[Theory]
	[InlineData(ConditionFlag.BoundByDuty)]
	[InlineData(ConditionFlag.BoundByDuty56)]
	[InlineData(ConditionFlag.BoundByDuty95)]
	public void DutiesAreRecognized(ConditionFlag condition)
	{
		Check(VisibilityTrigger.InDuty, () => _dalamud.DutyCondition = condition);
	}

	[Fact]
	public void LoginIsRecognized() => Check(VisibilityTrigger.LoggedIn, () => _dalamud.IsLoggedIn = true);

	[Fact]
	public void CombatIsRecognized() => Check(VisibilityTrigger.InCombat, () => _dalamud.IsInCombat = true);

	[Fact]
	public void PvPIsRecognized() => Check(VisibilityTrigger.InPvp, () => _dalamud.IsInPvP = true);

	/// <summary>
	/// Only the rule with the trigger may react to the change.
	/// </summary>
	private void Check(VisibilityTrigger trigger, Action change)
	{
		using GameEnvTracker tracker = new(_dalamud.Services, new ActManager(_dalamud.Services));
		Update(tracker);
		Assert.All(Enum.GetValues<VisibilityTrigger>(), t => Assert.False(IsMet(tracker, t)));

		change();
		Update(tracker);

		Assert.All(Enum.GetValues<VisibilityTrigger>(), t => Assert.Equal(t == trigger, IsMet(tracker, t)));
		Assert.False(IsMet(tracker, trigger, 30)); // has just changed
	}

	private static bool IsMet(GameEnvTracker tracker, VisibilityTrigger trigger, int delay = 0)
	{
		return VisibilityEvaluator.ComputeVisibility(BaseVisibility.Visible,
			[new VisibilityRule { Trigger = trigger, Action = VisibilityAction.Hide, DelaySeconds = delay }], tracker.CurrentEnvironment) == BaseVisibility.Hidden;
	}

	private void Update(GameEnvTracker tracker)
	{
		GameEnvironment before = tracker.CurrentEnvironment;
		Assert.True(SpinWait.SpinUntil(() =>
		{
			_dalamud.Update();
			return !ReferenceEquals(before, tracker.CurrentEnvironment);
		}, 2000));
	}
}
