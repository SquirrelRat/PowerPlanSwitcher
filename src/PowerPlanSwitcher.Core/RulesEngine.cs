namespace PowerPlanSwitcher.Core;

/// <summary>
/// What the switcher should do right now.
/// </summary>
public sealed record PlanTarget(
    Guid? PlanGuid,
    Activity Activity,
    PowerSource PowerSource,
    string Reason,
    bool Forced);

/// <summary>
/// Turns a snapshot into a target plan. A forced plan wins over the rules.
/// </summary>
public static class RulesEngine
{
    /// <summary>
    /// <paramref name="forcedPlanGuid"/> is null in Auto mode, otherwise the plan
    /// the user forced from the tray.
    /// </summary>
    public static PlanTarget Resolve(
        SystemSnapshot snapshot,
        IdleSettings idleSettings,
        PlanRules rules,
        Guid? forcedPlanGuid,
        BatteryRuleSettings? battery = null,
        IReadOnlyList<ProcessRuleSettings>? processRules = null,
        bool batteryLatched = false,
        string? forcedReason = null,
        ScheduleRuleSettings? schedule = null,
        DateTimeOffset? now = null)
    {
        var decision = IdleEvaluator.Evaluate(snapshot, idleSettings);
        var activity = decision.IsIdle ? Activity.Idle : Activity.Active;

        // Empty means Auto, same as null.
        if (forcedPlanGuid == Guid.Empty)
        {
            forcedPlanGuid = null;
        }

        if (forcedPlanGuid is not null)
        {
            return new PlanTarget(
                forcedPlanGuid,
                activity,
                snapshot.PowerSource,
                forcedReason ?? decision.Reason,
                Forced: true);
        }

        // Battery-low outranks the process rule; either rule with no plan
        // configured is inert and falls through to the next layer. Both layers
        // run before the unknown-power-source bail-out below: each has inputs
        // of its own (charge percent, running processes) that can be known
        // even when Windows cannot report AC line status (255). The forced
        // plan above still wins over everything.
        if (batteryLatched && battery is { Enabled: true, Plan: not null } && snapshot.BatteryPercent is not null)
        {
            return new PlanTarget(
                battery.Plan,
                activity,
                snapshot.PowerSource,
                $"battery {snapshot.BatteryPercent}%",
                Forced: false);
        }

        // Process rules in order: the first matching rule wins. Rules with
        // no plan configured are inert and fall through to the next rule.
        if (processRules is not null)
        {
            foreach (ProcessRuleSettings rule in processRules)
            {
                if (rule is { Enabled: true, Plan: not null } && rule.MatchesSnapshot(snapshot))
                {
                    return new PlanTarget(
                        rule.Plan,
                        activity,
                        snapshot.PowerSource,
                        rule.Reason(),
                        Forced: false);
                }
            }
        }

        // Schedule window: below battery/process, above the grid. Runs before
        // the unknown-power-source bail-out for the same reason battery and
        // process do: its input (the clock) is known regardless.
        if (schedule is { IsConfigured: true } && now is { } at && schedule.IsActiveAt(at))
        {
            return new PlanTarget(
                schedule.Plan,
                activity,
                snapshot.PowerSource,
                schedule.Reason(),
                Forced: false);
        }

        if (snapshot.PowerSource == PowerSource.Unknown)
        {
            return new PlanTarget(
                null,
                activity,
                PowerSource.Unknown,
                "power source unknown",
                Forced: false);
        }

        return new PlanTarget(
            rules.Get(activity, snapshot.PowerSource),
            activity,
            snapshot.PowerSource,
            decision.Reason,
            Forced: false);
    }
}
