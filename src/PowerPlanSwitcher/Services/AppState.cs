using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// The app's live state. Single threaded: only the PlanMonitor writes this, on the
/// UI thread, and the UI reads it on the same thread.
/// </summary>
public sealed class AppState
{
    public required AppConfig Config { get; set; }
    public required IReadOnlyList<PowerPlanInfo> Plans { get; set; }

    /// <summary>The plan the app forced, or null in Auto mode.</summary>
    public Guid? ForcedPlan { get; set; }

    /// <summary>Why the plan was forced (e.g. "hotkey"); journalled on the switch.</summary>
    public string? ForcedReason { get; set; }

    /// <summary>True while Windows Energy Saver defers automatic switching.</summary>
    public bool EnergySaverDeferred { get; set; }

    /// <summary>True when a power-plan Group Policy is enforced on this machine.</summary>
    public bool PolicyEnforced { get; set; }

    /// <summary>Session keep-awake mode. Never persisted.</summary>
    public AwakeMode AwakeMode { get; private set; } = AwakeMode.Off;

    /// <summary>When a timed keep-awake ends, or null.</summary>
    public DateTimeOffset? AwakeUntil { get; private set; }

    /// <summary>Whether keep-awake also holds the display on.</summary>
    public bool KeepScreenOn { get; private set; }

    public void SetAwake(AwakeMode mode, DateTimeOffset? until, bool keepScreenOn)
    {
        if (mode == AwakeMode.Timed && (until is null || until <= DateTimeOffset.Now))
        {
            ClearAwake();
            return;
        }

        AwakeMode = mode;
        AwakeUntil = mode == AwakeMode.Timed ? until : null;
        KeepScreenOn = keepScreenOn;
    }

    public void ClearAwake()
    {
        AwakeMode = AwakeMode.Off;
        AwakeUntil = null;
    }

    public bool IsAwakeExpired(DateTimeOffset now) =>
        AwakeMode == AwakeMode.Timed && AwakeUntil is not null && AwakeUntil <= now;

    /// <summary>The plan the OS reports as active right now.</summary>
    public PowerPlanInfo? ActivePlan { get; set; }

    /// <summary>What the last poll decided.</summary>
    public PlanTarget? Target { get; set; }

    public DateTimeOffset LastChanged { get; set; } = DateTimeOffset.Now;

    /// <summary>When the last poll finished, successful or not.</summary>
    public DateTimeOffset LastChecked { get; set; }

    public bool HasBattery { get; set; } = true;

    /// <summary>True while the user has paused switching for this session.</summary>
    public bool Paused { get; private set; }

    /// <summary>Null with <see cref="Paused"/> means "until restart".</summary>
    public DateTimeOffset? PausedUntil { get; private set; }

    /// <summary>The last problem worth showing the user, or null.</summary>
    public string? LastProblem { get; set; }

    /// <summary>What kind of problem <see cref="LastProblem"/> is, if any.</summary>
    public ProblemKind? LastProblemKind { get; set; }

    /// <summary>A newer release the user can install, or null.</summary>
    public PendingUpdate? PendingUpdate { get; set; }

    /// <summary>What the updater is doing right now, shown in the status card.</summary>
    public string? UpdateStatus { get; set; }

    /// <summary>True while an update check is running.</summary>
    public bool UpdateChecking { get; set; }

    private readonly List<SwitchRecord> _history = new();

    public IReadOnlyList<SwitchRecord> History => _history;

    public event Action? Changed;

    /// <summary>Raised after <see cref="History"/> changes; the app persists it from here.</summary>
    public event Action? HistoryChanged;

    public void NotifyChanged()
    {
        try
        {
            Changed?.Invoke();
        }
        catch (Exception)
        {
            // A UI listener must never break the monitor loop.
        }
    }

    public PowerPlanInfo? FindPlan(Guid? guid) =>
        guid is null ? null : Plans.FirstOrDefault(p => p.Guid == guid.Value);

    /// <summary>
    /// Identifies the current plan set. Changes when a plan is added, removed,
    /// or renamed, so UIs can rebuild their plan lists only then.
    /// </summary>
    public string PlansKey => string.Join("|", Plans.Select(p => p.Guid + ":" + p.Name));

    public void Pause(TimeSpan? duration)
    {
        if (duration is not null && duration.Value <= TimeSpan.Zero)
        {
            Resume();
            return;
        }

        Paused = true;
        PausedUntil = duration is null ? null : DateTimeOffset.Now.Add(duration.Value);
    }

    public void Resume()
    {
        Paused = false;
        PausedUntil = null;
    }

    public bool IsPauseExpired(DateTimeOffset now) =>
        Paused && PausedUntil is not null && PausedUntil.Value <= now;

    public void AddHistory(SwitchRecord record)
    {
        _history.Add(record);

        if (_history.Count > HistoryStore.MaxEntries)
        {
            _history.RemoveAt(0);
        }

        RaiseHistoryChanged();
    }

    /// <summary>Seeds the history from disk at startup (oldest first, capped).</summary>
    public void RestoreHistory(IReadOnlyList<SwitchRecord> records)
    {
        _history.Clear();
        foreach (SwitchRecord record in records)
        {
            _history.Add(record);
            if (_history.Count > HistoryStore.MaxEntries)
            {
                _history.RemoveAt(0);
            }
        }
    }

    private void RaiseHistoryChanged()
    {
        try
        {
            HistoryChanged?.Invoke();
        }
        catch (Exception)
        {
            // A persistence listener must never break the monitor loop.
        }
    }

    /// <summary>Clears a switch-related problem, leaving settings and load problems alone.</summary>
    public void ClearSwitchProblemOnly()
    {
        if (LastProblemKind is ProblemKind.TransientCheck
            or ProblemKind.TargetMissing
            or ProblemKind.SwitchFailed
            or ProblemKind.PowerSourceUnknown)
        {
            LastProblem = null;
            LastProblemKind = null;
        }
    }

    /// <summary>Joins the fields the UI shows, so the monitor can skip no-op refreshes.</summary>
    public string GetChangeSignature() => string.Join(
        "|",
        Plans.Count,
        PlansKey,
        ActivePlan?.Guid.ToString() ?? "none",
        ActivePlan?.Name ?? "",
        Target?.PlanGuid?.ToString() ?? "unset",
        Target?.Activity.ToString() ?? "?",
        Target?.PowerSource.ToString() ?? "?",
        Target?.Reason ?? "",
        Target?.Forced.ToString() ?? "",
        ForcedPlan?.ToString() ?? "auto",
        Paused,
        PausedUntil?.ToString() ?? "",
        ForcedReason ?? "",
        EnergySaverDeferred,
        PolicyEnforced,
        AwakeMode,
        AwakeUntil?.ToString() ?? "",
        KeepScreenOn,
        HasBattery,
        LastProblem ?? "",
        LastProblemKind?.ToString() ?? "",
        PendingUpdate?.Version ?? "",
        UpdateStatus ?? "",
        UpdateChecking);
}

/// <summary>A release that is newer than the running version.</summary>
public sealed record PendingUpdate(
    string Version,
    string ExeUrl,
    string HashUrl,
    string ReleasePageUrl);

/// <summary>One successful switch, kept for the recent-changes list.</summary>
public sealed record SwitchRecord(
    DateTimeOffset At,
    string PlanName,
    Activity Activity,
    PowerSource PowerSource,
    string Reason,
    bool Forced)
{
    public string Summary =>
        $"{At:HH:mm}  {PlanName}  {Activity.ToString().ToLowerInvariant()}, " +
        $"{PowerSource.ToString().ToLowerInvariant()} — {Reason}";
}

/// <summary>Why <see cref="AppState.LastProblem"/> is set.</summary>
public enum ProblemKind
{
    TransientCheck,
    TargetMissing,
    SwitchFailed,
    PowerSourceUnknown,
    ConfigLoad,
    SettingsWriteFailed,
    HotkeyChord,
}
