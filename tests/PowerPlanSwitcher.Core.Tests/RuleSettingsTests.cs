using PowerPlanSwitcher.Core;

namespace PowerPlanSwitcher.Core.Tests;

public sealed class RuleSettingsTests
{
    [Fact]
    public void BatterySettings_ClampsPercent()
    {
        var s = new BatteryRuleSettings { LowPercent = 500 };
        Assert.Equal(95, s.LowPercent);
    }

    [Fact]
    public void ProcessMatches_NormalizesNames()
    {
        var s = new ProcessRuleSettings { Enabled = true, ProcessName = "DEVENV.EXE" };
        Assert.True(s.Matches(new HashSet<string> { "devenv" }));
        Assert.False(s.Matches(null));
    }
}
