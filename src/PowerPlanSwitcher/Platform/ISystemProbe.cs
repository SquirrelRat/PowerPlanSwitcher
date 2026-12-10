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

    /// <summary>True when a power-plan Group Policy is enforced on this machine.</summary>
    bool IsPlanPolicyEnforced();

    void WatchLock(Action<bool> onChanged);
}
