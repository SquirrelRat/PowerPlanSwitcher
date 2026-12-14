using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;

namespace PowerPlanSwitcher.App.Tests;

public sealed class CliPipeTests
{
    [Fact]
    public void Pipe_RoundTripsOneLine()
    {
        using var server = new CliPipeServer(line => "echo:" + line);
        server.Start();

        Assert.Equal("echo:status", CliPipeClient.TrySend("status"));
        Assert.Equal("echo:set Balanced", CliPipeClient.TrySend("set Balanced"));
    }

    [Fact]
    public void ResolvePlan_GuidNameAndErrors()
    {
        var plans = new[]
        {
            new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
            new PowerPlanInfo(WellKnownPlans.HighPerformance, "High performance"),
            new PowerPlanInfo(Guid.NewGuid(), "Custom"),
            new PowerPlanInfo(Guid.NewGuid(), "Custom"),
        };

        Assert.Equal(WellKnownPlans.Balanced,
            CliRunner.ResolvePlan(plans, WellKnownPlans.Balanced.ToString()).Plan?.Guid);
        Assert.Equal(WellKnownPlans.HighPerformance,
            CliRunner.ResolvePlan(plans, "high performance").Plan?.Guid);
        Assert.NotNull(CliRunner.ResolvePlan(plans, "Custom").Error);       // ambiguous
        Assert.NotNull(CliRunner.ResolvePlan(plans, "Nope").Error);           // unknown name
        Assert.NotNull(CliRunner.ResolvePlan(plans, Guid.NewGuid().ToString()).Error); // unknown guid
    }

    [Fact]
    public void FormatPlanListJson_MarksActiveOnOneLine()
    {
        var plans = new[]
        {
            new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
            new PowerPlanInfo(WellKnownPlans.PowerSaver, "Power saver"),
        };

        string json = CliRunner.FormatPlanListJson(plans, WellKnownPlans.PowerSaver);

        Assert.DoesNotContain("\n", json);
        Assert.Contains("\"active\":true", json);
        Assert.Contains(WellKnownPlans.PowerSaver.ToString(), json);
    }
}
