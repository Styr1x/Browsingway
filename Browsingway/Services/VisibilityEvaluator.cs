using Browsingway;

namespace Browsingway.Services;

/// <summary>
/// Environment state used for evaluating visibility rules.
/// Provides current state and timing information for each condition.
/// </summary>
public sealed record GameEnvironment
{
	/// <summary>
	/// Whether ACT/IINACT is currently running.
	/// </summary>
	public bool IsActAvailable { get; init; }

	/// <summary>
	/// Seconds since ACT availability state last changed.
	/// </summary>
	public int SecondsSinceActChanged { get; init; }

	/// <summary>
	/// Whether the player is currently in combat.
	/// </summary>
	public bool IsInCombat { get; init; }

	/// <summary>
	/// Seconds since combat state last changed.
	/// </summary>
	public int SecondsSinceCombatChanged { get; init; }

	/// <summary>
	/// Whether the player is currently in PvP.
	/// </summary>
	public bool IsInPvP { get; init; }

	/// <summary>
	/// Seconds since PvP state last changed.
	/// </summary>
	public int SecondsSincePvPChanged { get; init; }

	/// <summary>
	/// Whether the player is currently in a duty, e.g. a dungeon.
	/// </summary>
	public bool IsInDuty { get; init; }

	/// <summary>
	/// Seconds since duty state last changed.
	/// </summary>
	public int SecondsSinceDutyChanged { get; init; }

	/// <summary>
	/// Whether a character is logged in. False for the title screen and the character selection.
	/// </summary>
	public bool IsLoggedIn { get; init; }

	/// <summary>
	/// Seconds since login state last changed.
	/// </summary>
	public int SecondsSinceLoginChanged { get; init; }
}

/// <summary>
/// Service that evaluates visibility rules to determine the effective visibility state.
/// </summary>
public static class VisibilityEvaluator
{
	/// <summary>
	/// Computes the effective visibility state for an overlay.
	/// Rules are evaluated in order; later rules can override earlier ones.
	/// </summary>
	/// <param name="baseVisibility">The base visibility state of the overlay.</param>
	/// <param name="rules">The list of visibility rules to evaluate.</param>
	/// <param name="environment">The current environment state.</param>
	/// <returns>The computed visibility state.</returns>
	public static BaseVisibility ComputeVisibility(
		BaseVisibility baseVisibility,
		IReadOnlyList<VisibilityRule> rules,
		GameEnvironment environment)
	{
		var currentVisibility = baseVisibility;

		foreach (var rule in rules)
		{
			if (!rule.Enabled)
				continue;

			bool conditionMet = EvaluateCondition(rule, environment);

			if (conditionMet)
			{
				currentVisibility = ApplyAction(currentVisibility, rule.Action);
			}
		}

		return currentVisibility;
	}

	/// <summary>
	/// Evaluates whether a rule's condition is met.
	/// </summary>
	private static bool EvaluateCondition(VisibilityRule rule, GameEnvironment environment)
	{
		bool triggerState = rule.Trigger switch
		{
			VisibilityTrigger.ActAvailable => environment.IsActAvailable,
			VisibilityTrigger.InCombat => environment.IsInCombat,
			VisibilityTrigger.InPvp => environment.IsInPvP,
			VisibilityTrigger.InDuty => environment.IsInDuty,
			VisibilityTrigger.LoggedIn => environment.IsLoggedIn,
			_ => false
		};

		int secondsSinceChanged = rule.Trigger switch
		{
			VisibilityTrigger.ActAvailable => environment.SecondsSinceActChanged,
			VisibilityTrigger.InCombat => environment.SecondsSinceCombatChanged,
			VisibilityTrigger.InPvp => environment.SecondsSincePvPChanged,
			VisibilityTrigger.InDuty => environment.SecondsSinceDutyChanged,
			VisibilityTrigger.LoggedIn => environment.SecondsSinceLoginChanged,
			_ => 0
		};

		// Apply negation
		bool conditionMet = rule.Negated ? !triggerState : triggerState;

		// Check delay - only apply rule if enough time has passed since the condition became true
		if (conditionMet && rule.DelaySeconds > 0)
		{
			conditionMet = secondsSinceChanged >= rule.DelaySeconds;
		}

		return conditionMet;
	}

	/// <summary>
	/// Applies a visibility action to the current state.
	/// </summary>
	private static BaseVisibility ApplyAction(BaseVisibility current, VisibilityAction action)
	{
		return action switch
		{
			VisibilityAction.Show => BaseVisibility.Visible,
			// Hidden overlays are running, nobody expects that hiding starts one
			VisibilityAction.Hide => current == BaseVisibility.Disabled ? current : BaseVisibility.Hidden,
			VisibilityAction.Enable => current == BaseVisibility.Disabled ? BaseVisibility.Visible : current,
			VisibilityAction.Disable => BaseVisibility.Disabled,
			_ => current
		};
	}
}
