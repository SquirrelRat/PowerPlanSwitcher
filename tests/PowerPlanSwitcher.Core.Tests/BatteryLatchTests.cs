using PowerPlanSwitcher.Core;
using Xunit;

namespace PowerPlanSwitcher.Core.Tests;

public sealed class BatteryLatchTests
{
    [Fact]
    public void BatteryLatch_HysteresisBandHoldsUntilPlusFive()
    {
        var s = new BatteryRuleSettings { Enabled = true, LowPercent = 30 };
        Assert.True(BatteryLatch.Next(true, 33, s, PowerSource.Battery, false));
        Assert.False(BatteryLatch.Next(true, 35, s, PowerSource.Battery, false));
        Assert.False(BatteryLatch.Next(false, 33, s, PowerSource.Battery, false));
        Assert.False(BatteryLatch.Next(true, 10, s, PowerSource.Battery, true)); // charging clears
    }

    [Fact]
    public void NullPercent_NeverTripsOrHolds()
    {
        var s = new BatteryRuleSettings { Enabled = true, LowPercent = 30 };
        Assert.False(BatteryLatch.Next(false, null, s, PowerSource.Battery, false));
        Assert.False(BatteryLatch.Next(true, null, s, PowerSource.Battery, false));
    }
}
