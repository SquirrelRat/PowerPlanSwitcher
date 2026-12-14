using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using System.Windows.Threading;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// Runs the app loop: watch the machine, decide, apply. A single
/// DispatcherTimer on the UI thread means no cross-thread state at all.
/// </summary>
public sealed class PlanMonitor : IPlanMonitor, IDisposable
{
    private readonly ISystemProbe _probe;
    private readonly AppState _state;
    private readonly IPowerPlanService _plans;
    private readonly IAwakeService _awake;
    private readonly Func<DateTimeOffset> _now;
    private readonly DispatcherTimer _timer;
    private string? _lastNotifiedSignature;
    private string? _loggedProblemKey;
    private bool _batteryLatched;
    private Guid? _lastSeenActive;

    // Plan enumeration and the policy registry read are relatively expensive and
    // rarely change; cache them briefly instead of paying on every pass. The
    // active plan is still read every pass (one cheap call) so external changes
    // are attributed promptly.
    private static readonly TimeSpan PlansCacheLifetime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PolicyCacheLifetime = TimeSpan.FromSeconds(30);
    private IReadOnlyList<PowerPlanInfo>? _cachedPlans;
    private DateTimeOffset _plansCachedAt = DateTimeOffset.MinValue;
    private bool? _cachedPolicy;
    private DateTimeOffset _policyCachedAt = DateTimeOffset.MinValue;

    public PlanMonitor(
        ISystemProbe probe,
        AppState state,
        IPowerPlanService plans,
        Func<DateTimeOffset>? now = null,
        IAwakeService? awake = null)
    {
        _probe = probe;
        _state = state;
        _plans = plans;
        _awake = awake ?? new AwakeService();
        _now = now ?? (() => DateTimeOffset.Now);

        _timer = new DispatcherTimer(
            TimeSpan.FromSeconds(_state.Config.ScanIntervalSeconds),
            DispatcherPriority.Background,
            OnTick,
            Dispatcher.CurrentDispatcher);
        _timer.Start();
    }

    /// <summary>Drops cached plan/policy reads; the next pass re-reads them immediately.</summary>
    public void InvalidateCaches()
    {
        _cachedPlans = null;
        _cachedPolicy = null;
    }

    /// <summary>Runs a pass right now, for a change made in the UI.</summary>
    public void RunNow()
    {
        try
        {
            RunPass();
        }
        catch (Exception ex)
        {
            // UI-triggered passes are not covered by the timer's guard.
            SetProblem(
                ProblemKind.TransientCheck,
                "A power check failed unexpectedly; will retry automatically.");
            AppLog.Error("run-now failed: " + ex);
            NotifyIfChanged();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        try
        {
            RunPass();
        }
        catch (Exception ex)
        {
            SetProblem(
                ProblemKind.TransientCheck,
                "A power check failed unexpectedly; will retry automatically.");
            AppLog.Error("poll failed: " + ex);
            NotifyIfChanged();
        }
    }

    /// <summary>
    /// One pass: refresh plans, decide what should be active, apply it.
    /// Called only from guarded entry points; still never lets timer state break.
    /// </summary>
    private void RunPass()
    {
        // The scan timer is user-settable; follow it without a restart.
        try
        {
            _timer.Interval = TimeSpan.FromSeconds(_state.Config.ScanIntervalSeconds);
        }
        catch (Exception)
        {
        }

        DateTimeOffset now = _now();
        _state.LastChecked = now;

        if (_state.Paused && _state.IsPauseExpired(now))
        {
            _state.Resume();
            AppLog.Info("pause ended");
        }

        // Sensing continues on paused/deferred passes; only automatic
        // application is gated (see below).

        if (_state.IsAwakeExpired(now))
        {
            _state.ClearAwake();
            AppLog.Info("keep-awake ended");
        }

        _awake.Apply(_state.AwakeMode != AwakeMode.Off, _state.KeepScreenOn);

        IReadOnlyList<PowerPlanInfo>? plans;
        if (_cachedPlans is not null && now - _plansCachedAt < PlansCacheLifetime)
        {
            plans = _cachedPlans;
        }
        else
        {
            plans = _plans.ListPlans();
            if (plans is null && _cachedPlans is not null)
            {
                // Keep using the last known list rather than failing every pass.
                plans = _cachedPlans;
                LogProblemOnce("plans-stale", "WARN", "refreshing power plans failed; using cached list");
            }
            else if (plans is null)
            {
                SetProblem(
                    ProblemKind.TransientCheck,
                    "Could not read the power plans. Will retry.");
                LogProblemOnce("plans", "ERROR", "listing power plans failed");
                NotifyIfChanged();
                return;
            }
            else
            {
                _cachedPlans = plans;
                _plansCachedAt = now;
            }
        }

        _state.Plans = plans!;

        PowerPlanInfo? active = _plans.GetActivePlan();
        if (active is null)
        {
            SetProblem(
                ProblemKind.TransientCheck,
                "Could not read the active power plan. Will retry.");
            LogProblemOnce("active", "ERROR", "reading the active power plan failed");
            NotifyIfChanged();
            return;
        }

        _state.ActivePlan = active;

        // One OS read for all power-status values (was five separate calls).
        PowerStatusSnapshot power = _probe.GetPowerStatusSnapshot();
        _state.HasBattery = power.HasBattery;

        // Only sense processes when a rule can actually fire, and only the
        // kind it needs: full enumeration for Running-mode rules (expensive),
        // just the foreground name for Foreground-mode rules.
        IReadOnlyList<ProcessRuleSettings> processRules = _state.Config.ProcessRules;
        bool anyRunningRule = processRules.Any(r => r.IsConfigured && r.Mode == ProcessRuleMode.Running);
        bool anyForegroundRule = processRules.Any(r => r.IsConfigured && r.Mode == ProcessRuleMode.Foreground);

        IReadOnlySet<string> runningProcesses = anyRunningRule
            ? _probe.GetRunningProcessNames()
            : new HashSet<string>();
        string? foregroundProcess = anyForegroundRule
            ? _probe.GetForegroundProcessName()
            : null;

        var snapshot = new SystemSnapshot(
            _probe.GetInputIdleTime(),
            _probe.IsScreensaverRunning(),
            _probe.IsWorkstationLocked(),
            power.PowerSource,
            power.BatteryPercent,
            power.IsCharging,
            power.EnergySaverOn,
            runningProcesses,
            foregroundProcess);

        _state.EnergySaverDeferred = snapshot.EnergySaverOn;

        if (_cachedPolicy is null || now - _policyCachedAt >= PolicyCacheLifetime)
        {
            _cachedPolicy = _probe.IsPlanPolicyEnforced();
            _policyCachedAt = now;
        }

        _state.PolicyEnforced = _cachedPolicy.Value;

        _batteryLatched = BatteryLatch.Next(
            _batteryLatched,
            snapshot.BatteryPercent,
            _state.Config.Battery,
            snapshot.PowerSource,
            snapshot.IsCharging);

        var target = RulesEngine.Resolve(
            snapshot,
            _state.Config.Idle,
            _state.Config.Rules,
            _state.ForcedPlan,
            _state.Config.Battery,
            processRules,
            _batteryLatched,
            _state.ForcedReason,
            _state.Config.Schedule,
            now);

        _state.Target = target;

        // Attribute a plan change we did not make (OEM tool, policy, another
        // app). First pass only baselines. Runs on paused/deferred passes too.
        if (_lastSeenActive is not null
            && active.Guid != _lastSeenActive.Value)
        {
            _state.AddHistory(new SwitchRecord(
                now,
                active.Name,
                target.Activity,
                target.PowerSource,
                "external change",
                false));
            AppLog.Info("external plan change: " + active.Name);
        }

        _lastSeenActive = active.Guid;

        if (target.PlanGuid is null)
        {
            if (target.PowerSource == PowerSource.Unknown)
            {
                SetProblem(
                    ProblemKind.PowerSourceUnknown,
                    "Windows could not report the power source, so the plan was left alone.");
                LogProblemOnce("source", "WARN", "power source unknown, leaving the plan alone");
            }
            else
            {
                // An unset cell means "leave the plan alone", and it clears any
                // switch problem caused by the cell that was set before.
                _state.ClearSwitchProblemOnly();
                ClearProblemLog();
            }

            NotifyIfChanged();
            return;
        }

        bool blocked = _state.Paused || _state.EnergySaverDeferred || _state.PolicyEnforced;
        if (blocked && !target.Forced)
        {
            // Informational deferral, not an error: state is sensed and shown,
            // automatic layers simply do not apply. Forced plans still apply.
            // One key per pass: LogProblemOnce holds a single key, so separate
            // saver/policy calls would alternate and log every pass when both are on.
            if (_state.EnergySaverDeferred && _state.PolicyEnforced)
            {
                LogProblemOnce("saver+policy", "WARN", "automatic switching deferred: energy saver is on and a power plan policy is enforced");
            }
            else if (_state.EnergySaverDeferred)
            {
                LogProblemOnce("saver", "WARN", "automatic switching deferred: energy saver is on");
            }
            else if (_state.PolicyEnforced)
            {
                LogProblemOnce("policy", "WARN", "automatic switching deferred: power plan policy enforced");
            }

            NotifyIfChanged();
            return;
        }

        if (_state.FindPlan(target.PlanGuid) is null)
        {
            // That plan no longer exists on this machine: treat it as an unset
            // cell instead of failing a switch every two seconds.
            SetProblem(
                ProblemKind.TargetMissing,
                "The planned power plan is no longer on this PC, so nothing was switched.");
            LogProblemOnce(
                "missing:" + target.PlanGuid,
                "WARN",
                "target plan missing, leaving the active plan alone: " + target.PlanGuid);
            NotifyIfChanged();
            return;
        }

        if (_state.ActivePlan?.Guid == target.PlanGuid.Value)
        {
            _state.ClearSwitchProblemOnly();
            ClearProblemLog();
            NotifyIfChanged();
            return;
        }

        if (_plans.TryApply(target.PlanGuid.Value))
        {
            _lastSeenActive = target.PlanGuid.Value;
            _state.ActivePlan = _state.FindPlan(target.PlanGuid);
            _state.LastChanged = now;
            _state.AddHistory(new SwitchRecord(
                now,
                _state.ActivePlan?.Name ?? target.PlanGuid.Value.ToString(),
                target.Activity,
                target.PowerSource,
                target.Reason,
                target.Forced));
            _state.ClearSwitchProblemOnly();
            ClearProblemLog();
            AppLog.Info(
                $"switched to {_state.ActivePlan?.Name ?? target.PlanGuid.Value.ToString()} " +
                $"({target.Activity}, {target.PowerSource}, {target.Reason})");
        }
        else
        {
            SetProblem(
                ProblemKind.SwitchFailed,
                $"Could not switch to {_state.FindPlan(target.PlanGuid)?.Name ?? target.PlanGuid.Value.ToString()}.");
            LogProblemOnce(
                "switch:" + target.PlanGuid,
                "ERROR",
                "switch failed for plan " + target.PlanGuid);
        }

        NotifyIfChanged();
    }

    private void SetProblem(ProblemKind kind, string message)
    {
        _state.LastProblem = message;
        _state.LastProblemKind = kind;
    }

    private void LogProblemOnce(string key, string level, string message)
    {
        if (string.Equals(_loggedProblemKey, key, StringComparison.Ordinal))
        {
            return;
        }

        _loggedProblemKey = key;

        if (level == "ERROR")
        {
            AppLog.Error(message);
        }
        else
        {
            AppLog.Warn(message);
        }
    }

    private void ClearProblemLog() => _loggedProblemKey = null;

    /// <summary>
    /// Notifies the UI only when something worth showing changed, so the tray
    /// and the settings window are not rebuilt on every 2-second poll.
    /// </summary>
    private void NotifyIfChanged()
    {
        string signature = _state.GetChangeSignature();

        if (signature == _lastNotifiedSignature)
        {
            return;
        }

        _lastNotifiedSignature = signature;
        _state.NotifyChanged();
    }

    public void Dispose()
    {
        try
        {
            _awake.Apply(false, false);
        }
        catch (Exception)
        {
        }

        try
        {
            _timer.Stop();
        }
        catch (Exception)
        {
        }
    }
}
