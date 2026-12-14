using PowerPlanSwitcher.Core;

namespace PowerPlanSwitcher.Platform;

/// <summary>Reads the machine state the rules need.</summary>
public interface ISystemProbe : IDisposable
{
    TimeSpan GetInputIdleTime();

    bool IsScreensaverRunning();

    bool IsWorkstationLocked();

    PowerSource GetPowerSource();

    bool HasBattery();

    /// <summary>Battery charge percent, or null when Windows did not say.</summary>
    int? GetBatteryPercent();

    /// <summary>True when the battery is charging.</summary>
    bool IsCharging();

    /// <summary>True when the energy saver (battery saver) is on.</summary>
    bool IsEnergySaverOn();

    /// <summary>Normalised names (lower-case, no `.exe`) of running processes.</summary>
    IReadOnlySet<string> GetRunningProcessNames();

    /// <summary>
    /// Normalised name of the process owning the foreground window, or null
    /// when there is none / it could not be read. Default: null.
    /// </summary>
    string? GetForegroundProcessName() => null;

    /// <summary>True when a power-plan Group Policy is enforced on this machine.</summary>
    bool IsPlanPolicyEnforced();

    /// <summary>
    /// Everything power-status related from one OS read. The default implementation
    /// composes the individual getters for probes that do not override it.
    /// </summary>
    PowerStatusSnapshot GetPowerStatusSnapshot() => new(
        GetPowerSource(),
        GetBatteryPercent(),
        IsCharging(),
        IsEnergySaverOn(),
        HasBattery());

    void WatchLock(Action<bool> onChanged);

    /// <summary>
    /// Starts listening for AC/battery changes so the monitor can react at once
    /// instead of waiting for the next poll. <paramref name="onChanged"/> may fire
    /// off the UI thread; callers must marshal. Default is a no-op (polling only).
    /// </summary>
    void WatchPowerMode(Action onChanged) { }
}
