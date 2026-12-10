using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Services;

namespace PowerPlanSwitcher.App.Tests;

public sealed class TrayNotificationTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 22, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Notify_OnlyOwnNewSwitchWhenEnabled()
    {
        var rec = new SwitchRecord(Now, "Balanced", Activity.Active, PowerSource.Ac, "user active", false);
        Assert.True(TrayNotification.ShouldNotify(rec, true, null));
        Assert.False(TrayNotification.ShouldNotify(rec, false, null));
        Assert.False(TrayNotification.ShouldNotify(rec with { Reason = "external change" }, true, null));
        Assert.False(TrayNotification.ShouldNotify(rec, true, Now));
    }
}
