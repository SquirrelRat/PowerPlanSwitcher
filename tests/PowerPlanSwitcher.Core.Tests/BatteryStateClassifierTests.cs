using PowerPlanSwitcher.Core;

namespace PowerPlanSwitcher.Core.Tests;

public sealed class BatteryStateClassifierTests
{
    [Theory]
    [InlineData((byte)255, null)]
    [InlineData((byte)24, 24)]
    [InlineData((byte)100, 100)]
    public void Percent_MapsUnknownToNull(byte raw, int? expected) =>
        Assert.Equal(expected, BatteryStateClassifier.Percent(raw));

    [Fact]
    public void Charging_RequiresBit0AndBatteryPresent()
    {
        Assert.True(BatteryStateClassifier.IsCharging(1));
        Assert.False(BatteryStateClassifier.IsCharging(128 | 1));
        Assert.False(BatteryStateClassifier.IsCharging(255));
    }

    [Fact]
    public void EnergySaver_IsBit0() => Assert.True(BatteryStateClassifier.IsEnergySaverOn(1));
}
