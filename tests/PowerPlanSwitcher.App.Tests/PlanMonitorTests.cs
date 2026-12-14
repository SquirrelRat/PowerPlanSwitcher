using System.IO;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;

namespace PowerPlanSwitcher.App.Tests;

// AppLog is a shared static: log-touching test classes must not run in parallel.
[Collection("AppLog")]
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
        public string? Foreground { get; set; }
        public int ForegroundCalls { get; private set; }

        public string? GetForegroundProcessName()
        {
            ForegroundCalls++;
            return Foreground;
        }

        public TimeSpan GetInputIdleTime() => Idle;
        public bool IsScreensaverRunning() => false;
        public bool IsWorkstationLocked() => false;
        public PowerSource GetPowerSource() => Source;
        public bool HasBattery() => true;
        public int? GetBatteryPercent() => BatteryPercent;
        public bool IsCharging() => Charging;
        public bool IsEnergySaverOn() => EnergySaver;
        public int ProcessCalls { get; private set; }

        public IReadOnlySet<string> GetRunningProcessNames()
        {
            ProcessCalls++;
            return Processes;
        }
        public int SnapshotCalls { get; private set; }
        public int PolicyCalls { get; private set; }

        public bool IsPlanPolicyEnforced()
        {
            PolicyCalls++;
            return PolicyEnforced;
        }

        public PowerStatusSnapshot GetPowerStatusSnapshot()
        {
            SnapshotCalls++;
            return new PowerStatusSnapshot(Source, BatteryPercent, Charging, EnergySaver, true);
        }

        public void WatchLock(Action<bool> onChanged) { }
        public void WatchPowerMode(Action onChanged) { }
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

        public bool FailApply { get; set; }

        public void SetActiveExternally(Guid guid) => _active = All.First(p => p.Guid == guid);

        public int ListCalls { get; private set; }

        public IReadOnlyList<PowerPlanInfo>? ListPlans()
        {
            ListCalls++;
            return All;
        }

        public PowerPlanInfo? GetActivePlan() => _active;

        public Guid? TryDuplicatePlan(Guid templateGuid) => null;

        public bool TryApply(Guid planGuid)
        {
            if (FailApply)
            {
                return false;
            }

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

    [Fact]
    public void ExternalChange_BackToSelfAppliedPlan_IsRecordedAgain()
    {
        var probe = new FakeProbe { Idle = TimeSpan.FromMinutes(10) };
        var plans = new FakePlans(Balanced);
        var (mon, state) = MonitorWith(probe, plans);
        using var _ = mon;

        mon.RunNow(); // own apply: Power saver (idle on AC)
        Assert.Contains(plans.Applied, g => g == PowerSaver);

        // While paused the monitor cannot re-apply, so an external round-trip
        // back to the formerly self-applied plan must still be recorded.
        state.Pause(null);
        plans.SetActiveExternally(Balanced);
        mon.RunNow();
        plans.SetActiveExternally(PowerSaver);
        mon.RunNow();

        Assert.Equal(2, state.History.Count(h => h.Reason == "external change"));
    }

    [Fact]
    public void ExternalChange_WhilePaused_IsRecordedOnce()
    {
        var plans = new FakePlans(Balanced);
        var (mon, state) = MonitorWith(new FakeProbe(), plans);
        using var _ = mon;

        mon.RunNow(); // baseline
        state.Pause(null);
        plans.SetActiveExternally(HighPerformance);
        mon.RunNow();

        Assert.Single(state.History, h => h.Reason == "external change");
        Assert.Empty(plans.Applied); // paused: sensed, not applied

        mon.RunNow();
        Assert.Single(state.History, h => h.Reason == "external change");
    }

    [Fact]
    public void ProcessEnumeration_SkippedWhenProcessRuleDisabled()
    {
        var probe = new FakeProbe();
        var (mon, _) = MonitorWith(probe, new FakePlans(Balanced));
        using var _ = mon;

        mon.RunNow();

        Assert.Equal(0, probe.ProcessCalls);
    }

    [Fact]
    public void ProcessEnumeration_RunsWhenProcessRuleEnabledWithPlan()
    {
        var probe = new FakeProbe { Processes = new HashSet<string> { "devenv" } };
        var (mon, state) = MonitorWith(probe, new FakePlans(Balanced));
        using var _ = mon;
        state.Config.ProcessRule = new ProcessRuleSettings
        {
            Enabled = true,
            ProcessName = "devenv",
            Plan = HighPerformance,
        };

        mon.RunNow();

        Assert.True(probe.ProcessCalls >= 1);
    }

    [Fact]
    public void BothDeferrals_LogOncePerTransition()
    {
        var probe = new FakeProbe { EnergySaver = true, PolicyEnforced = true };
        var (mon, _) = MonitorWith(probe, new FakePlans(Balanced));
        using var _ = mon;

        int CountDeferralLines() =>
            File.Exists(AppLog.LogPath)
                ? File.ReadAllText(AppLog.LogPath).Split("automatic switching deferred").Length - 1
                : 0;

        int before = CountDeferralLines();
        mon.RunNow();
        mon.RunNow();

        Assert.Equal(1, CountDeferralLines() - before);
    }

    [Fact]
    public void ForegroundRule_SensesForegroundOnly_NotFullEnumeration()
    {
        var probe = new FakeProbe { Foreground = "game", Processes = new HashSet<string> { "game" } };
        var plans = new FakePlans(Balanced);
        var (mon, state) = MonitorWith(probe, plans);
        using var _ = mon;
        state.Config.ProcessRules.Add(new ProcessRuleSettings
        {
            Enabled = true,
            Mode = ProcessRuleMode.Foreground,
            ProcessName = "game",
            Plan = HighPerformance,
        });

        mon.RunNow();

        Assert.Equal(1, probe.ForegroundCalls);
        Assert.Equal(0, probe.ProcessCalls);
        Assert.Contains(plans.Applied, g => g == HighPerformance);
    }

    [Fact]
    public void NoProcessRules_SensesNeitherProcessesNorForeground()
    {
        var probe = new FakeProbe { Foreground = "game" };
        var (mon, _) = MonitorWith(probe, new FakePlans(Balanced));
        using var _ = mon;

        mon.RunNow();

        Assert.Equal(0, probe.ForegroundCalls);
        Assert.Equal(0, probe.ProcessCalls);
    }

    [Fact]
    public void PowerStatus_IsReadOncePerPass_AndPlansAndPolicyAreCached()
    {
        var probe = new FakeProbe();
        var plans = new FakePlans(Balanced);
        var (mon, _) = MonitorWith(probe, plans);
        using var _ = mon;

        mon.RunNow();
        mon.RunNow();

        Assert.Equal(2, probe.SnapshotCalls);
        Assert.Equal(1, plans.ListCalls);
        Assert.Equal(1, probe.PolicyCalls);

        mon.InvalidateCaches();
        mon.RunNow();

        Assert.Equal(3, probe.SnapshotCalls);
        Assert.Equal(2, plans.ListCalls);
        Assert.Equal(2, probe.PolicyCalls);
    }

    [Fact]
    public void ForcedFailure_ShowsProblemAndNoHistory()
    {
        var probe = new FakeProbe { EnergySaver = true };
        var plans = new FakePlans(Balanced) { FailApply = true };
        var (mon, state) = MonitorWith(probe, plans, forced: HighPerformance);
        using var _ = mon;

        mon.RunNow();

        Assert.False(string.IsNullOrWhiteSpace(state.LastProblem));
        Assert.Empty(state.History);
    }
}
