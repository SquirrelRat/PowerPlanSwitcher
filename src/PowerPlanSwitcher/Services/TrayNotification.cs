namespace PowerPlanSwitcher.Services;

/// <summary>Decides whether a switch deserves a tray notification. Pure, testable.</summary>
public static class TrayNotification
{
    public static bool ShouldNotify(SwitchRecord? latest, bool enabled, DateTimeOffset? lastNotifiedAt) =>
        enabled
        && latest is not null
        && latest.Reason != "external change"
        && latest.At != lastNotifiedAt;
}
