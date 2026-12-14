namespace PowerPlanSwitcher.Core;

/// <summary>
/// An immutable picture of everything the rules need, captured at one moment.
/// </summary>
public sealed record SystemSnapshot(
    TimeSpan InputIdleTime,
    bool ScreensaverRunning,
    bool WorkstationLocked,
    PowerSource PowerSource,
    int? BatteryPercent = null,
    bool IsCharging = false,
    bool EnergySaverOn = false,
    IReadOnlySet<string>? RunningProcesses = null,
    string? ForegroundProcess = null);
