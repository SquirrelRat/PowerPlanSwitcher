namespace PowerPlanSwitcher.Core.Tests;

public sealed class PowerModeTests
{
    [Fact]
    public void ToGuid_UsesDocumentedPowrprofGuids()
    {
        Assert.Equal(new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a"), PowerModes.ToGuid(PowerMode.BestEfficiency));
        Assert.Equal(Guid.Empty, PowerModes.ToGuid(PowerMode.Balanced));
        Assert.Equal(new Guid("ded574b5-45a0-4f42-8737-46345c09c238"), PowerModes.ToGuid(PowerMode.BestPerformance));
    }

    [Fact]
    public void FromGuid_RoundTripsEveryMode()
    {
        foreach (PowerMode mode in PowerModes.All)
        {
            Assert.Equal(mode, PowerModes.FromGuid(PowerModes.ToGuid(mode)));
        }
    }

    [Fact]
    public void FromGuid_EmptyIsBalanced_AndUnknownIsNull()
    {
        Assert.Equal(PowerMode.Balanced, PowerModes.FromGuid(Guid.Empty));
        Assert.Null(PowerModes.FromGuid(Guid.NewGuid()));
        Assert.Null(PowerModes.FromGuid(WellKnownPlans.Balanced));
    }

    [Fact]
    public void All_IsInSliderOrderWithDisplayNames()
    {
        Assert.Equal(
            new[] { PowerMode.BestEfficiency, PowerMode.Balanced, PowerMode.BestPerformance },
            PowerModes.All);
        Assert.Equal("Best efficiency", PowerModes.DisplayName(PowerMode.BestEfficiency));
        Assert.Equal("Balanced", PowerModes.DisplayName(PowerMode.Balanced));
        Assert.Equal("Best performance", PowerModes.DisplayName(PowerMode.BestPerformance));
    }
}
