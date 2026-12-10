namespace PowerPlanSwitcher.Core;

/// <summary>
/// Stateful-by-value hysteresis for the battery-low override: trips at or
/// below the threshold, holds until charge rises 5 points above it. Any
/// non-trip condition (AC, charging, unknown percent, rule disabled) clears it.
/// </summary>
public static class BatteryLatch
{
    public const int ReleaseMarginPercent = 5;

    public static bool Next(
        bool latched,
        int? percent,
        BatteryRuleSettings settings,
        PowerSource source,
        bool isCharging)
    {
        if (!settings.Enabled || source != PowerSource.Battery || isCharging || percent is null)
        {
            return false;
        }

        return latched
            ? percent.Value < settings.LowPercent + ReleaseMarginPercent
            : percent.Value <= settings.LowPercent;
    }
}
