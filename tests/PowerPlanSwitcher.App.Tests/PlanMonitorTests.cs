using System.IO;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;

namespace PowerPlanSwitcher.App.Tests;

public sealed class PlanMonitorTests : IDisposable
{
    private static readonly Guid Balanced = WellKnownPlans.Balanced;
    private static readonly Guid PowerSaver = WellKnownPlans.PowerSaver;
    private static readonly Guid HighPerformance = WellKnownPlans.HighPerformance;

    private readonly string _logDirectory;

    public PlanMonitorTests()
    {
        _logDirectory = Path.Combine(
            Path.GetTempPath(),
            "pps-monitor-tests-" + Guid.NewGuid().ToString("n"));
        AppLog.Configure(_logDirectory);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
        catch
        {
            // best effort cleanup in a temp directory
        }
    }

    private sealed class FakeProbe : ISystemProbe
    {
        public bool EnergySaver { get; set; }
        public bool PolicyEnforced { get; set; }
        public int? BatteryPercent { get; set; }
        public bool Charging { get; set; }
        public TimeSpan Idle { get; set; } = TimeSpan.Zero;
        public PowerSource Source { get; set; } = PowerSource.Ac;
        public IReadOnlySet<string> Processes { get; set; } = new HashSet<string>();

        public TimeSpan GetInputIdleTime() => Idle;
        public bool IsScreensaverRunning() => false;
        public bool IsWorkstationLocked() => false;
        public PowerSource GetPowerSource() => Source;
        public bool HasBattery() => true;
        public int? GetBatteryPercent() => BatteryPercent;
        public bool IsCharging() => Charging;
        public bool IsEnergySaverOn() => EnergySaver;
        public IReadOnlySet<string> GetRunningProcessNames() => Processes;
        public bool IsPlanPolicyEnforced() => PolicyEnforced;
        public void WatchLock(Action<bool> onChanged) { }
        public void Dispose() { }
    }

    private sealed class FakePlans : IPowerPlanService
    {
        private static readonly PowerPlanInfo[] All =
        {
            new(Balanced, "Balanced"),
            new(PowerSaver, "Power saver"),
            new(HighPerformance, "High performance"),
        };

        private PowerPlanInfo _active;

        public FakePlans(Guid active) => _active = All.First(p => p.Guid == active);

        public List<Guid> Applied { get; } = new();

        public void SetActiveExternally(Guid guid) => _active = All.First(p => p.Guid == guid);

        public IReadOnlyList<PowerPlanInfo>? ListPlans() => All;

        public PowerPlanInfo? GetActivePlan() => _active;

        public Guid? TryDuplicatePlan(Guid templateGuid) => null;

        public bool TryApply(Guid planGuid)
        {
            var plan = All.FirstOrDefault(p => p.Guid == planGuid);
            if (plan is null)
            {
                return false;
            }

            Applied.Add(planGuid);
            _active = plan;
            return true;
        }
    }

    private sealed class FakeAwake : IAwakeService
    {
        public bool LastKeepAwake { get; private set; }
        public bool LastKeepScreenOn { get; private set; }

        public void Apply(bool keepAwake, bool keepScreenOn)
        {
            LastKeepAwake = keepAwake;
            LastKeepScreenOn = keepScreenOn;
        }
    }

    private static (PlanMonitor Monitor, AppState State) MonitorWith(
        FakeProbe probe, FakePlans plans, Guid? forced = null, IAwakeService? awake = null)
    {
        var state = new AppState
        {
            Config = AppConfig.CreateDefault(),
            Plans = Array.Empty<PowerPlanInfo>(),
            ForcedPlan = forced,
        };
        var monitor = new PlanMonitor(probe, state, plans,
            () => new DateTimeOffset(2026, 12, 9, 22, 0, 0, TimeSpan.Zero), awake);
        return (monitor, state);
    }

    [Fact]
    public void EnergySaverOn_DefersAutomaticApplyButStillReadsState()
    {
        var probe = new FakeProbe { EnergySaver = true };
        var plans = new FakePlans(Balanced);
        var (mon, state) = MonitorWith(probe, plans);
        using var _ = mon;

        mon.RunNow();

        Assert.Empty(plans.Applied);               // no automatic apply
        Assert.True(state.EnergySaverDeferred);
        Assert.NotNull(state.Target);          // sensing continued
    }

    [Fact]
    public void ForcedPlan_AppliesDuringEnergySaver()
    {
        var probe = new FakeProbe { EnergySaver = true };
        var plans = new FakePlans(Balanced);
        var (mon, _) = MonitorWith(probe, plans, forced: HighPerformance);
        using var _ = mon;

        mon.RunNow();

        Assert.Equal(new[] { HighPerformance }, plans.Applied);
    }

    [Fact]
    public void ExternalChange_IsRecordedOnceWithReason()
    {
        var plans = new FakePlans(Balanced);
        var (mon, state) = MonitorWith(new FakeProbe(), plans);
        using var _ = mon;

        mon.RunNow(); // baseline
        plans.SetActiveExternally(HighPerformance);
        mon.RunNow();

        var rec = Assert.Single(state.History, h => h.Reason == "external change");
        Assert.Equal("High performance", rec.PlanName);

        mon.RunNow();
        Assert.Single(state.History, h => h.Reason == "external change"); // not duplicated
    }

    [Fact]
    public void OwnApply_IsNotRecordedAsExternal()
    {
        var probe = new FakeProbe { Idle = TimeSpan.FromMinutes(10) };
        var plans = new FakePlans(Balanced);
        var (mon, state) = MonitorWith(probe, plans);
        using var _ = mon;

        mon.RunNow(); // applies Power saver per matrix

        Assert.DoesNotContain(state.History, h => h.Reason == "external change");
    }

    [Fact]
    public void TimedAwake_ExpiresAndReleases()
    {
        var awake = new FakeAwake();
        var (mon, state) = MonitorWith(new FakeProbe(), new FakePlans(Balanced), awake: awake);
        using var _ = mon;

        state.SetAwake(AwakeMode.Timed, new DateTimeOffset(2026, 12, 9, 21, 0, 0, TimeSpan.Zero), keepScreenOn: true);
        mon.RunNow();

        Assert.Equal(AwakeMode.Off, state.AwakeMode);
        Assert.False(awake.LastKeepAwake); // released on expiry
    }
}
