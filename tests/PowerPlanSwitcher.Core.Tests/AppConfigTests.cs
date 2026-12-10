using PowerPlanSwitcher.Core;
using Xunit;

namespace PowerPlanSwitcher.Core.Tests;

public sealed class AppConfigTests
{
    [Fact]
    public void ScanInterval_DefaultsToTwoSeconds()
    {
        Assert.Equal(2, new AppConfig().ScanIntervalSeconds);
    }

    [Fact]
    public void StartWithWindows_DefaultsToOff()
    {
        Assert.False(new AppConfig().StartWithWindows);
    }

    [Fact]
    public void CheckForUpdates_DefaultsToOn()
    {
        Assert.True(new AppConfig().CheckForUpdates);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-30, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(30, 30)]
    [InlineData(60, 60)]
    [InlineData(61, 60)]
    [InlineData(3600, 60)]
    public void ScanIntervalSeconds_IsClampedToOneToSixty(int input, int expected)
    {
        var config = new AppConfig { ScanIntervalSeconds = input };

        Assert.Equal(expected, config.ScanIntervalSeconds);
    }

    [Fact]
    public void Defaults_NewSectionsOffAndEmpty()
    {
        var c = AppConfig.CreateDefault();
        Assert.False(c.Battery.Enabled); Assert.Equal(30, c.Battery.LowPercent); Assert.Null(c.Battery.Plan);
        Assert.False(c.ProcessRule.Enabled); Assert.Equal("", c.ProcessRule.ProcessName);
        Assert.False(c.NotificationsEnabled); Assert.False(c.HotkeyEnabled);
    }
}
