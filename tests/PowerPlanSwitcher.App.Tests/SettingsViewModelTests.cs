using System.IO;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;
using PowerPlanSwitcher.Settings;

namespace PowerPlanSwitcher.App.Tests;

// AppLog is a shared static: log-touching test classes must not run in parallel.
[Collection("AppLog")]
public sealed class SettingsViewModelTests : IDisposable
{
    private static readonly Guid Missing = new("11111111-1111-1111-1111-111111111111");
    private readonly string _logDirectory;

    public SettingsViewModelTests()
    {
        _logDirectory = Path.Combine(
            Path.GetTempPath(),
            "pps-app-tests-" + Guid.NewGuid().ToString("n"));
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

    private sealed class FakeMonitor : IPlanMonitor
    {
        public int Calls { get; private set; }
        public int Invalidations { get; private set; }

        public void RunNow() => Calls++;

        public void InvalidateCaches() => Invalidations++;
    }

    private static (AppState State, SettingsViewModel ViewModel, FakeMonitor Monitor) Create()
    {
        var state = new AppState
        {
            Config = new AppConfig(),
            Plans = new[]
            {
                new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
                new PowerPlanInfo(WellKnownPlans.PowerSaver, "Power saver"),
            },
            ActivePlan = new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
            Target = new PlanTarget(
                WellKnownPlans.Balanced,
                Activity.Active,
                PowerSource.Ac,
                "user active",
                false),
            HasBattery = true,
        };

        var monitor = new FakeMonitor();
        var viewModel = new SettingsViewModel(state, monitor);
        viewModel.RefreshFromState();
        return (state, viewModel, monitor);
    }

    [Fact]
    public void CheckForUpdates_RoundTripsIntoTheConfig()
    {
        var (state, viewModel, _) = Create();

        Assert.True(viewModel.CheckForUpdates);

        viewModel.CheckForUpdates = false;

        Assert.False(state.Config.CheckForUpdates);
    }

    [Fact]
    public void UpdateLine_ShowsThePendingVersionAndFollowsState()
    {
        var (state, viewModel, _) = Create();

        Assert.Contains("up to date", viewModel.UpdateLine, StringComparison.OrdinalIgnoreCase);
        Assert.False(viewModel.CanUpdate);

        state.PendingUpdate = new PendingUpdate("0.9.9", "exe", "hash", "page");
        viewModel.RefreshFromState();

        Assert.Contains("0.9.9", viewModel.UpdateLine);
        Assert.True(viewModel.CanUpdate);

        state.PendingUpdate = null;
        state.UpdateStatus = "Downloading update";
        viewModel.RefreshFromState();

        Assert.Contains("Downloading update", viewModel.UpdateNote);
        Assert.True(viewModel.HasUpdateNote);
    }

    [Fact]
    public void RecentChangesCard_HidesWhenNothingHappened()
    {
        var (state, viewModel, _) = Create();

        Assert.False(viewModel.HasRecentChanges);

        state.AddHistory(new SwitchRecord(
            DateTimeOffset.Now, "Balanced", Activity.Active, PowerSource.Ac, "test", false));
        viewModel.RefreshFromState();

        Assert.True(viewModel.HasRecentChanges);
    }

    [Fact]
    public void StatusDot_KnowsIdleActiveAndNoTarget()
    {
        var (state, viewModel, _) = Create();

        Assert.True(viewModel.HasTarget);
        Assert.False(viewModel.ShowIdleDot);

        state.Target = new PlanTarget(
            WellKnownPlans.PowerSaver, Activity.Idle, PowerSource.Battery, "input timeout", false);
        viewModel.RefreshFromState();

        Assert.True(viewModel.ShowIdleDot);

        state.Target = null;
        viewModel.RefreshFromState();

        Assert.False(viewModel.HasTarget);
        Assert.False(viewModel.ShowIdleDot);
    }

    [Fact]
    public void MissingPlan_IsShownAsMissing_NotAsNotSet()
    {
        var (state, viewModel, _) = Create();
        state.Config.Rules.Set(Activity.Active, PowerSource.Ac, Missing);

        viewModel.RefreshFromState();

        Assert.Equal(Missing, viewModel.SelectedActiveAc?.Guid);
        Assert.Equal("Missing plan", viewModel.SelectedActiveAc?.Name);
    }

    [Fact]
    public void CommitRules_WritesAllFourCellsAndRunsTheMonitor()
    {
        var (state, viewModel, monitor) = Create();
        viewModel.ActiveAcPlan = WellKnownPlans.Balanced;
        viewModel.ActiveBatteryPlan = WellKnownPlans.PowerSaver;
        viewModel.IdleAcPlan = WellKnownPlans.PowerSaver;
        viewModel.IdleBatteryPlan = null;

        bool saved = viewModel.CommitRules();

        Assert.True(saved);
        Assert.Equal(WellKnownPlans.Balanced, state.Config.Rules.Get(Activity.Active, PowerSource.Ac));
        Assert.Equal(WellKnownPlans.PowerSaver, state.Config.Rules.Get(Activity.Active, PowerSource.Battery));
        Assert.Equal(WellKnownPlans.PowerSaver, state.Config.Rules.Get(Activity.Idle, PowerSource.Ac));
        Assert.Null(state.Config.Rules.Get(Activity.Idle, PowerSource.Battery));
        Assert.Equal(1, monitor.Calls);
    }

    [Fact]
    public void ReturnToAutomatic_ClearsTheForcedPlan()
    {
        var (state, viewModel, monitor) = Create();
        state.ForcedPlan = WellKnownPlans.HighPerformance;
        viewModel.RefreshFromState();
        Assert.True(viewModel.IsForced);

        viewModel.ReturnToAutomatic();

        Assert.Null(state.ForcedPlan);
        Assert.False(viewModel.IsForced);
        Assert.Equal(1, monitor.Calls);
    }

    [Fact]
    public void StatusLine_ShowsPaused()
    {
        var (state, viewModel, _) = Create();
        state.Pause(null);

        viewModel.RefreshFromState();

        Assert.EndsWith("(paused)", viewModel.StatusLine);
        Assert.Equal("Paused", viewModel.ModeLabel);
        Assert.True(viewModel.IsPaused);
        Assert.False(viewModel.CanPause);
    }

    [Fact]
    public void StatusDetail_UnknownPowerSource_IsReadable()
    {
        var (state, viewModel, _) = Create();
        state.Target = new PlanTarget(
            null,
            Activity.Idle,
            PowerSource.Unknown,
            "power source unknown",
            false);

        viewModel.RefreshFromState();

        Assert.Contains("power source unknown", viewModel.StatusDetail);
        Assert.DoesNotContain("  ", viewModel.StatusDetail);
    }

    [Fact]
    public void RecentChanges_AreNewestFirst()
    {
        var (state, viewModel, _) = Create();
        state.AddHistory(new SwitchRecord(
            DateTimeOffset.Now.AddMinutes(-1), "first", Activity.Active, PowerSource.Ac, "test", false));
        state.AddHistory(new SwitchRecord(
            DateTimeOffset.Now, "second", Activity.Idle, PowerSource.Battery, "test", false));

        viewModel.RefreshFromState();

        Assert.Equal("second", viewModel.RecentChanges[0].PlanName);
        Assert.Equal("first", viewModel.RecentChanges[1].PlanName);
    }

    [Fact]
    public void ShowBattery_FollowsTheLiveState()
    {
        var (state, viewModel, _) = Create();
        state.HasBattery = false;

        viewModel.RefreshFromState();

        Assert.False(viewModel.ShowBattery);
    }

    private sealed class FakePlanService : IPowerPlanService
    {
        private readonly List<PowerPlanInfo> _plans = new()
        {
            new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
            new PowerPlanInfo(WellKnownPlans.PowerSaver, "Power saver"),
        };

        public FakePlanService(Guid? duplicateResult) => DuplicateResult = duplicateResult;

        public Guid? DuplicateResult { get; }
        public int DuplicateCalls { get; private set; }

        public IReadOnlyList<PowerPlanInfo>? ListPlans() => _plans.ToArray();
        public PowerPlanInfo? GetActivePlan() => _plans[0];
        public bool TryApply(Guid planGuid) => false;

        public Guid? TryDuplicatePlan(Guid templateGuid)
        {
            DuplicateCalls++;
            if (DuplicateResult is not { } guid)
            {
                return null;
            }

            _plans.Add(new PowerPlanInfo(guid, "Duplicate plan"));
            return guid;
        }
    }

    private static (AppState State, SettingsViewModel ViewModel, FakePlanService Service) VmWith(
        FakePlanService service, Action<AppConfig> configure)
    {
        var state = new AppState
        {
            Config = AppConfig.CreateDefault(),
            Plans = service.ListPlans()!,
            ActivePlan = new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced"),
            HasBattery = true,
        };
        configure(state.Config);
        var viewModel = new SettingsViewModel(state, new FakeMonitor(), service);
        viewModel.RefreshFromState();
        return (state, viewModel, service);
    }

    [Fact]
    public void CreateMissingPlan_RepointsAllHoldersOnce()
    {
        var newGuid = new Guid("22222222-2222-2222-2222-222222222222");
        var (state, vm, svc) = VmWith(new FakePlanService(newGuid), c =>
        {
            c.Rules.AcActive = WellKnownPlans.HighPerformance;
            c.Battery.Plan = WellKnownPlans.HighPerformance;
        });

        Assert.True(vm.CanCreateMissingPlan);
        Assert.True(vm.CreateMissingPlan());
        Assert.Equal(newGuid, state.Config.Rules.AcActive);
        Assert.Equal(newGuid, state.Config.Battery.Plan);
        Assert.Equal(1, svc.DuplicateCalls);
    }

    [Fact]
    public void CreateMissingPlan_DuplicateFailureChangesNothing()
    {
        var (state, vm, _) = VmWith(new FakePlanService(null), c =>
            c.Rules.AcActive = WellKnownPlans.HighPerformance);

        Assert.False(vm.CreateMissingPlan());
        Assert.Equal(WellKnownPlans.HighPerformance, state.Config.Rules.AcActive);
        Assert.Contains("Could not create", state.LastProblem ?? "");
        Assert.False(vm.CanCreateMissingPlan); // failure must not re-offer forever
    }

    [Fact]
    public void RefreshFromState_PreservesContextPlans()
    {
        var (state, vm, _) = VmWith(new FakePlanService(null), c =>
        {
            c.Battery.Plan = WellKnownPlans.HighPerformance;
            c.ProcessRule.Plan = WellKnownPlans.PowerSaver;
        });

        vm.RefreshFromState();
        vm.RefreshFromState();

        Assert.Equal(WellKnownPlans.HighPerformance, state.Config.Battery.Plan);
        Assert.Equal(WellKnownPlans.PowerSaver, state.Config.ProcessRule.Plan);
    }

    [Fact]
    public void BatterySettings_SaveImmediatelyToConfig()
    {
        var (state, vm, _) = Create();

        vm.BatteryEnabled = true;
        vm.BatteryLowPercent = 25;

        Assert.True(state.Config.Battery.Enabled);
        Assert.Equal(25, state.Config.Battery.LowPercent);
    }

    [Fact]
    public void CanCheckUpdates_FalseWhileChecking()
    {
        var (state, viewModel, _) = Create();

        Assert.True(viewModel.CanCheckUpdates);

        state.UpdateChecking = true;
        viewModel.RefreshFromState();

        Assert.False(viewModel.CanCheckUpdates);
    }

    [Fact]
    public void CheckNow_InvokesCallbackOnceAndNotWhileChecking()
    {
        var state = new AppState
        {
            Config = AppConfig.CreateDefault(),
            Plans = new[] { new PowerPlanInfo(WellKnownPlans.Balanced, "Balanced") },
            HasBattery = true,
        };
        int calls = 0;
        var viewModel = new SettingsViewModel(state, new FakeMonitor(), checkNow: () => calls++);
        viewModel.RefreshFromState();

        viewModel.CheckNow();
        Assert.Equal(1, calls);

        state.UpdateChecking = true;
        viewModel.RefreshFromState();
        viewModel.CheckNow();
        Assert.Equal(1, calls);
    }

    [Fact]
    public void HotkeyChordText_ValidUpdatesConfig_InvalidKeepsItAndReports()
    {
        var (state, vm, _) = Create();

        vm.HotkeyChordText = "Ctrl+Shift+F5";
        Assert.Equal(HotkeyChord.ModControl | HotkeyChord.ModShift, state.Config.HotkeyModifiers);
        Assert.Equal(0x74u, state.Config.HotkeyVirtualKey);
        Assert.Null(state.LastProblem);

        vm.HotkeyChordText = "banana";
        Assert.Equal(HotkeyChord.ModControl | HotkeyChord.ModShift, state.Config.HotkeyModifiers);
        Assert.Equal(0x74u, state.Config.HotkeyVirtualKey);
        Assert.Equal(ProblemKind.HotkeyChord, state.LastProblemKind);
        Assert.Contains("banana", state.LastProblem ?? "");

        vm.HotkeyChordText = "Alt+Q";
        Assert.Equal(HotkeyChord.ModAlt, state.Config.HotkeyModifiers);
        Assert.Equal((uint)'Q', state.Config.HotkeyVirtualKey);
        Assert.Null(state.LastProblem);
        Assert.Null(state.LastProblemKind);
    }

    [Fact]
    public void Schedule_RoundTripsThroughViewModel()
    {
        var (state, vm, _) = Create();

        Assert.False(vm.ScheduleEnabled);
        Assert.Equal(0, vm.ScheduleStartMinutes);

        vm.ScheduleEnabled = true;
        vm.ScheduleStartMinutes = 22 * 60;
        vm.ScheduleEndMinutes = 6 * 60;

        Assert.True(state.Config.Schedule.Enabled);
        Assert.Equal(22 * 60, state.Config.Schedule.StartMinutes);
        Assert.Equal(6 * 60, state.Config.Schedule.EndMinutes);
        Assert.NotNull(vm.SelectedScheduleStart);
        Assert.Equal("22:00", vm.SelectedScheduleStart!.Label);
        Assert.Equal("06:00", vm.SelectedScheduleEnd!.Label);
    }

    [Fact]
    public void DeferredText_ExplainsEnergySaver()
    {
        var (state, vm, _) = Create();
        state.EnergySaverDeferred = true;

        vm.RefreshFromState();

        Assert.True(vm.IsDeferred);
        Assert.Contains("Energy saver", vm.DeferredText);
    }
}
