namespace PowerPlanSwitcher.Core;

/// <summary>
/// Maps raw SYSTEM_POWER_STATUS bytes to battery facts. Pure logic, kept in
/// Core so it is unit-testable. BatteryLifePercent 255 means unknown.
/// BatteryFlag bit 0 is charging; bit 7 (128) means no system battery.
/// SystemStatusFlag bit 0 means the energy saver is on.
/// </summary>
public static class BatteryStateClassifier
{
    private const byte Unknown = 255;
    private const byte NoSystemBatteryFlag = 128;
    private const byte ChargingFlag = 1;

    /// <summary>Battery charge percent, or null when Windows did not say.</summary>
    public static int? Percent(byte batteryLifePercent) =>
        batteryLifePercent == Unknown ? null : Math.Min((int)batteryLifePercent, 100);

    /// <summary>True when the battery is charging.</summary>
    public static bool IsCharging(byte batteryFlag) =>
        batteryFlag != Unknown
        && (batteryFlag & NoSystemBatteryFlag) == 0
        && (batteryFlag & ChargingFlag) != 0;

    /// <summary>True when the energy saver (battery saver) is on.</summary>
    public static bool IsEnergySaverOn(byte systemStatusFlag) =>
        (systemStatusFlag & 1) != 0;
}
