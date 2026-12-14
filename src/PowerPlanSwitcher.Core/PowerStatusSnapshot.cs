namespace PowerPlanSwitcher.Core;

/// <summary>
/// One read of everything the system probe's power status has to offer.
/// Captured from a single GetSystemPowerStatus call so a
/// monitor pass never mixes values from different moments.
/// </summary>
public sealed record PowerStatusSnapshot(
    PowerSource PowerSource,
    int? BatteryPercent,
    bool IsCharging,
    bool EnergySaverOn,
    bool HasBattery);
