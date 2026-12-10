# P0+P1 Context Release (0.4.0) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task (default: inline, one context, TDD per task, one combined final review). Use superpowers:subagent-driven-development only when the partner explicitly asks for per-task review gates or the plan is too long for one context. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Ship all report P0 (trust) and P1 (context) features in one 0.4.0 release: reason-labelled journal, external-change attribution, Energy Saver/policy deferral, hidden-template plan creation, battery thresholds, charging state, one process-presence rule, keep-awake, hotkey cycling and opt-in notifications.

**Architecture:** Extend the existing single-threaded loop — `ISystemProbe` feeds an enriched `SystemSnapshot`, `RulesEngine.Resolve` picks the target by explicit precedence, `PlanMonitor` owns sensing-always passes, deferral gating, external-change detection, keep-awake application and journal records; `SettingsViewModel`/tray surface the new state.

**Tech Stack:** C# / .NET 8 WPF (`net8.0-windows`), powrprof + kernel32 + user32 P/Invoke, xUnit tests, `dotnet test powerplan.slnx`.

**Spec:** `docs/superpowers/specs/2026-12-09-p0-p1-context-release-design.md`

## Global Constraints

- .NET 8 WPF, SDK 9.0.200+ to build (`global.json`); solution file `powerplan.slnx`.
- Probe/service surface never throws to callers; pure classification logic lives in Core (precedent `PowerSourceClassifier`).
- Precedence (highest first): Force → Pause → Energy Saver/policy deferral → battery-low → process-presence → 4-cell matrix.
- All new features default OFF (battery rule, process rule, notifications, hotkey); upgrading changes no switching behaviour except P0 display/deferral states.
- Config is additive only (no `AppConfig.Version` bump); new sections carry `JsonExtensionData` like `IdleSettings`; settings save immediately on change.
- Paused/deferred passes keep sensing (probes, active-plan reads, external attribution, keep-awake expiry, battery latch); only automatic application is gated.
- Enabled-but-incomplete battery/process rules are inert (fall through); hotkey cycling is sticky forced plan with reason `hotkey`.
- New UI: themed controls, accessible names, visible focus, per-monitor DPI (existing patterns in `SettingsWindow.xaml`).
- One commit per task (`feat:`/`fix:` conventional subject).

## Review Focus

- Desktop with no battery / percent 255 (unknown): battery-low never trips, no crash, matrix unaffected — pinned in Task 2 (classifier) and Task 5 (engine).
- Hand-edited config with enabled-but-incomplete rules (null plan, empty process name): inert fall-through, never shadows matrix — pinned in Task 5.
- Force pressed while Energy Saver/policy deferral active: forced apply attempted once with honest read-back, no per-pass error loop — pinned in Task 6.
- External change made while paused: attributed exactly once based on last-pass baseline, no false record for our own pre-pause apply — pinned in Task 7.
- `PowerDuplicateScheme` failure (access denied): status problem shown once, no duplicate-plan accumulation, no repeated offers — pinned in Task 9.

---

### Task 1: Journal shows reasons (SwitchRecord.Summary)

**Files:**
- Modify: `src/PowerPlanSwitcher/Services/AppState.cs:150-161` (`SwitchRecord.Summary`)
- Test: `tests/PowerPlanSwitcher.App.Tests/AppStateTests.cs`

**Interfaces:**
- Consumes: existing `SwitchRecord(DateTimeOffset, string, Activity, PowerSource, string Reason, bool Forced)`.
- Produces: `Summary` format `"{At:HH:mm}  {PlanName}  {activity}, {source} — {Reason}"` (lower-cased activity/source as today).

- [ ] **Step 1: Write the failing test**

```csharp
[Fact]
public void Summary_IncludesReason()
{
    var r = new SwitchRecord(new DateTimeOffset(2026, 12, 9, 21, 30, 0, TimeSpan.Zero),
        "Power saver", Activity.Idle, PowerSource.Battery, "no input for 5 min", false);
    Assert.Contains("no input for 5 min", r.Summary);
    Assert.Contains("Power saver", r.Summary);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test powerplan.slnx --filter AppStateTests`
Expected: FAIL — Summary lacks the reason text.

- [ ] **Step 3: Implement** — append `— {Reason}` to `Summary` in `AppState.cs`. No other behaviour change.

- [ ] **Step 4: Run test to verify it passes**

Run: `dotnet test powerplan.slnx --filter AppStateTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/Services/AppState.cs tests/PowerPlanSwitcher.App.Tests/AppStateTests.cs
git commit -m "feat: show switch reason in recent-changes summary"
```

### Task 2: Core snapshot fields, battery classifier, rule settings types

**Files:**
- Create: `src/PowerPlanSwitcher.Core/BatteryStateClassifier.cs`
- Create: `src/PowerPlanSwitcher.Core/BatteryRuleSettings.cs`
- Create: `src/PowerPlanSwitcher.Core/ProcessRuleSettings.cs`
- Modify: `src/PowerPlanSwitcher.Core/SystemSnapshot.cs`
- Test: `tests/PowerPlanSwitcher.Core.Tests/BatteryStateClassifierTests.cs`
- Test: `tests/PowerPlanSwitcher.Core.Tests/RuleSettingsTests.cs` (new)

**Interfaces:**
- Consumes: raw Win32 values (SystemPowerStatus fields; docs: `winbase/ns-winbase-system_power_status`).
- Produces:
  - `SystemSnapshot(TimeSpan, bool, bool, PowerSource, int? BatteryPercent = null, bool IsCharging = false, bool EnergySaverOn = false, IReadOnlySet<string>? RunningProcesses = null)`
  - `BatteryStateClassifier.Percent(byte) -> int?` (255→null, else min(v,100)); `IsCharging(byte batteryFlag) -> bool` (flag!=255 && (flag&128)==0 && (flag&1)!=0); `IsEnergySaverOn(byte) -> bool` ((v&1)!=0)
  - `BatteryRuleSettings { bool Enabled=false; int LowPercent=30 (clamp 5..95); Guid? Plan; [JsonExtensionData] }`
  - `ProcessRuleSettings { bool Enabled=false; string ProcessName=""; Guid? Plan; [JsonExtensionData]; bool Matches(IReadOnlySet<string>? running) }`
  - `ProcessRuleSettings.Normalize(string?) -> string` (trim, lower-case, strip trailing `.exe`)

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData((byte)255, null)] [InlineData((byte)24, 24)] [InlineData((byte)100, 100)]
public void Percent_MapsUnknownToNull(byte raw, int? expected) =>
    Assert.Equal(expected, BatteryStateClassifier.Percent(raw));

[Fact] public void Charging_RequiresBit0AndBatteryPresent() {
    Assert.True(BatteryStateClassifier.IsCharging(1));
    Assert.False(BatteryStateClassifier.IsCharging(128 | 1));
    Assert.False(BatteryStateClassifier.IsCharging(255));
}
[Fact] public void EnergySaver_IsBit0() => Assert.True(BatteryStateClassifier.IsEnergySaverOn(1));

[Fact] public void BatterySettings_ClampsPercent() {
    var s = new BatteryRuleSettings { LowPercent = 500 };
    Assert.Equal(95, s.LowPercent);
}
[Fact] public void ProcessMatches_NormalizesNames() {
    var s = new ProcessRuleSettings { Enabled = true, ProcessName = "DEVENV.EXE" };
    Assert.True(s.Matches(new HashSet<string> { "devenv" }));
    Assert.False(s.Matches(null));
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test powerplan.slnx --filter "BatteryStateClassifierTests|RuleSettingsTests"`
Expected: FAIL — types do not exist.

- [ ] **Step 3: Implement** the three Core files + snapshot fields exactly as in Interfaces. `Matches` returns false when disabled, name empty after normalize, or set is null.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter "BatteryStateClassifierTests|RuleSettingsTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher.Core/BatteryStateClassifier.cs src/PowerPlanSwitcher.Core/BatteryRuleSettings.cs src/PowerPlanSwitcher.Core/ProcessRuleSettings.cs src/PowerPlanSwitcher.Core/SystemSnapshot.cs tests/PowerPlanSwitcher.Core.Tests/BatteryStateClassifierTests.cs tests/PowerPlanSwitcher.Core.Tests/RuleSettingsTests.cs
git commit -m "feat: add battery snapshot fields, classifier and rule settings types"
```

### Task 3: Probe implementations (battery, charging, saver, processes, policy)

**Files:**
- Modify: `src/PowerPlanSwitcher/Platform/ISystemProbe.cs`
- Modify: `src/PowerPlanSwitcher/Platform/SystemProbe.cs`
- Test: `tests/PowerPlanSwitcher.Core.Tests/BatteryStateClassifierTests.cs` (existing, from Task 2 — affected suite)

**Interfaces:**
- Consumes: Task 2 `BatteryStateClassifier`, `ProcessRuleSettings.Normalize`.
- Produces on `ISystemProbe`:
  - `int? GetBatteryPercent()`
  - `bool IsCharging()`
  - `bool IsEnergySaverOn()`
  - `IReadOnlySet<string> GetRunningProcessNames()`
  - `bool IsPlanPolicyEnforced()`
- Produces on `SystemProbe`: implementations using existing `SystemPowerStatus` P/Invoke; process names via `System.Diagnostics.Process.GetProcesses()` (name only, disposed handles); policy via registry read of the Power Management policies key (see Step 3).

- [ ] **Step 1: Write the failing test** — add to `BatteryStateClassifierTests` (from Task 2) the no-battery edge case if absent: `IsCharging(128|1) == false` (already asserted in Task 2's snippet — verify presence, do not duplicate). The RED for this platform task is the compile break: add the five `ISystemProbe` members first in Step 3 order — interface, then fakes — and confirm implementers fail to build before implementing `SystemProbe`.

Run: `dotnet test powerplan.slnx`
Expected: baseline PASS before interface change; after adding interface members only, FAIL (compile) naming `SystemProbe` and test fakes.

- [ ] **Step 2: Run to verify failure** (same command; expected compile errors naming the new members).

- [ ] **Step 3: Implement**
  - In `SystemProbe`, add private `bool TryGetPowerStatus(out SystemPowerStatus)` reusing the existing P/Invoke; the three battery members read through it and the Task 2 classifier; every member never throws (catch → null/false/empty set).
  - Policy: consts `PolicyKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\Power Management"` and the enforced value names for “Select an active power plan” / “Specify a custom active power plan”. **Before coding, verify the exact key/value names from Microsoft Group Policy power-management documentation; if verification fails, keep `IsPlanPolicyEnforced()` returning false with a TODO comment naming the unverified key — fail-safe per spec.** Registry read via `Registry.LocalMachine.OpenBaseKey(Registry64)` guarded try/catch, `using` disposal.
  - Update every test fake implementing `ISystemProbe` (search `ISystemProbe` in tests) with the five members returning defaults.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter BatteryStateClassifierTests` then `dotnet build powerplan.slnx`
Expected: PASS / build succeeds.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/Platform/ISystemProbe.cs src/PowerPlanSwitcher/Platform/SystemProbe.cs tests
git commit -m "feat: probe battery percent, charging, energy saver, processes and policy"
```

### Task 4: Config wiring for new settings

**Files:**
- Modify: `src/PowerPlanSwitcher.Core/AppConfig.cs`
- Test: `tests/PowerPlanSwitcher.Core.Tests/AppConfigTests.cs`, `tests/PowerPlanSwitcher.Core.Tests/ConfigStoreTests.cs` (existing suites)

**Interfaces:**
- Consumes: Task 2 `BatteryRuleSettings`, `ProcessRuleSettings`.
- Produces on `AppConfig`: `BatteryRuleSettings Battery {get;set;} = new()`, `ProcessRuleSettings ProcessRule {get;set;} = new()`, `bool NotificationsEnabled {get;set;} = false`, `bool HotkeyEnabled {get;set;} = false`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Defaults_NewSectionsOffAndEmpty()
{
    var c = AppConfig.CreateDefault();
    Assert.False(c.Battery.Enabled); Assert.Equal(30, c.Battery.LowPercent); Assert.Null(c.Battery.Plan);
    Assert.False(c.ProcessRule.Enabled); Assert.Equal("", c.ProcessRule.ProcessName);
    Assert.False(c.NotificationsEnabled); Assert.False(c.HotkeyEnabled);
}
[Fact]
public void RoundTrip_PreservesNewSections()
{
    var c = AppConfig.CreateDefault();
    c.Battery = new BatteryRuleSettings { Enabled = true, LowPercent = 20 };
    c.NotificationsEnabled = true;
    var loaded = ConfigStoreRoundTrip(c); // existing test helper/pattern in ConfigStoreTests
    Assert.True(loaded.Battery.Enabled); Assert.Equal(20, loaded.Battery.LowPercent);
    Assert.True(loaded.NotificationsEnabled);
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test powerplan.slnx --filter "AppConfigTests|ConfigStoreTests"`
Expected: FAIL — members missing.

- [ ] **Step 3: Implement** the four members on `AppConfig` (auto-properties; clamping lives in settings types from Task 2). No `Version` change.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter "AppConfigTests|ConfigStoreTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher.Core/AppConfig.cs tests/PowerPlanSwitcher.Core.Tests/AppConfigTests.cs tests/PowerPlanSwitcher.Core.Tests/ConfigStoreTests.cs
git commit -m "feat: persist battery/process rule and notification/hotkey settings"
```

### Task 5: RulesEngine battery + process precedence, battery latch

**Files:**
- Create: `src/PowerPlanSwitcher.Core/BatteryLatch.cs`
- Modify: `src/PowerPlanSwitcher.Core/RulesEngine.cs`
- Test: `tests/PowerPlanSwitcher.Core.Tests/RulesEngineTests.cs`, `tests/PowerPlanSwitcher.Core.Tests/BatteryLatchTests.cs` (new)

**Interfaces:**
- Consumes: Task 2 settings + snapshot fields.
- Produces:
  - `BatteryLatch.Next(bool latched, int? percent, BatteryRuleSettings s, PowerSource src, bool isCharging) -> bool` — true when enabled && src==Battery && !charging && percent!=null && (latched ? percent < threshold+5 : percent <= threshold); false otherwise (any non-trip condition clears latch except hysteresis band).
  - `RulesEngine.Resolve(snapshot, idleSettings, rules, forcedPlanGuid, BatteryRuleSettings? battery = null, ProcessRuleSettings? process = null, bool batteryLatched = false, string? forcedReason = null) -> PlanTarget`
  - Precedence inside Resolve: forced (`forcedReason ?? decision.Reason`) → batteryLatched && battery enabled && battery.Plan!=null (reason `battery {pct}%`) → process enabled && Matches && Plan!=null (reason `{normalized} running`) → matrix. Unknown source still returns null target before battery/process (battery requires Battery source anyway).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void BatteryLatched_WinsOverMatrixAndProcess()
{
    var snap = Snap(power: PowerSource.Battery, pct: 24, procs: new HashSet<string>{"devenv"});
    var t = RulesEngine.Resolve(snap, Idle(), Rules(),
        forcedPlanGuid: null,
        battery: new BatteryRuleSettings { Enabled = true, LowPercent = 30, Plan = PowerSaver },
        process: new ProcessRuleSettings { Enabled = true, ProcessName = "devenv", Plan = HighPerformance },
        batteryLatched: true);
    Assert.Equal(PowerSaver, t.PlanGuid);
    Assert.Equal("battery 24%", t.Reason);
}
[Fact]
public void ProcessRule_SecondWhenBatteryRuleInert()
{
    var snap = Snap(power: PowerSource.Battery, pct: 24, procs: new HashSet<string>{"devenv"});
    var t = RulesEngine.Resolve(snap, Idle(), Rules(), null,
        battery: new BatteryRuleSettings { Enabled = true, LowPercent = 30, Plan = null },
        process: new ProcessRuleSettings { Enabled = true, ProcessName = "devenv.exe", Plan = HighPerformance });
    Assert.Equal(HighPerformance, t.PlanGuid);
    Assert.Equal("devenv running", t.Reason);
}
[Fact]
public void BatteryLatch_HysteresisBandHoldsUntilPlusFive()
{
    var s = new BatteryRuleSettings { Enabled = true, LowPercent = 30 };
    Assert.True(BatteryLatch.Next(true, 33, s, PowerSource.Battery, false));
    Assert.False(BatteryLatch.Next(true, 35, s, PowerSource.Battery, false));
    Assert.False(BatteryLatch.Next(false, 33, s, PowerSource.Battery, false));
    Assert.False(BatteryLatch.Next(true, 10, s, PowerSource.Battery, true)); // charging clears
}
```

(`Snap`/`Idle`/`Rules` helpers: adapt to the existing `RulesEngineTests` construction patterns.)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test powerplan.slnx --filter "RulesEngineTests|BatteryLatchTests"`
Expected: FAIL — new parameters/latch type missing.

- [ ] **Step 3: Implement** `BatteryLatch.Next` and the `Resolve` precedence exactly as in Interfaces. Enabled-but-incomplete rules fall through (null plan treated as not configured).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter "RulesEngineTests|BatteryLatchTests"`
Expected: PASS (existing forced/unknown-source tests unchanged: default `forcedReason` keeps prior reason behaviour).

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher.Core/BatteryLatch.cs src/PowerPlanSwitcher.Core/RulesEngine.cs tests/PowerPlanSwitcher.Core.Tests/RulesEngineTests.cs tests/PowerPlanSwitcher.Core.Tests/BatteryLatchTests.cs
git commit -m "feat: battery-low and process-presence layers in rules engine"
```

### Task 6: Monitor sensing-always passes + Energy Saver/policy deferral

**Files:**
- Modify: `src/PowerPlanSwitcher/Services/AppState.cs` (add `EnergySaverDeferred`, `PolicyEnforced` to state + `GetChangeSignature`)
- Modify: `src/PowerPlanSwitcher/Services/PlanMonitor.cs` (`RunPass` restructure)
- Test: `tests/PowerPlanSwitcher.App.Tests/PlanMonitorTests.cs` (new)
- Test: `tests/PowerPlanSwitcher.App.Tests/AppStateTests.cs`

**Interfaces:**
- Consumes: Task 3 probe members, Task 5 `Resolve`/`BatteryLatch`, `SystemSnapshot` fields.
- Produces:
  - `AppState.EnergySaverDeferred : bool {get;set;}`, `AppState.PolicyEnforced : bool {get;set;}` (both in change signature).
  - `PlanMonitor` pass order: pause-expiry check → read plans/active → probe snapshot (incl. policy/saver/battery/process) → update latch → resolve target → gate application.
  - Gating: automatic layers blocked when `Paused || EnergySaverDeferred || PolicyEnforced` and target is not forced; forced targets still attempt apply once per pass via existing read-back path. Deferral sets informational state only (no `LastProblem` error); transition logged once via existing `LogProblemOnce` mechanism with keys `saver` / `policy`.

- [ ] **Step 1: Write the failing tests** (fakes: `FakeProbe : ISystemProbe`, `FakePlans : IPowerPlanService` in the test file, following existing App.Tests patterns)

```csharp
[Fact]
public void EnergySaverOn_DefersAutomaticApplyButStillReadsState()
{
    var probe = new FakeProbe { EnergySaver = true };
    var plans = new FakePlans(active: Balanced);
    var mon = MonitorWith(probe, plans);
    mon.RunNow();
    Assert.Empty(plans.Applied);               // no automatic apply
    Assert.True(mon.State.EnergySaverDeferred);
    Assert.NotNull(mon.State.Target);          // sensing continued
}
[Fact]
public void ForcedPlan_AppliesDuringEnergySaver()
{
    var probe = new FakeProbe { EnergySaver = true };
    var plans = new FakePlans(active: Balanced);
    var mon = MonitorWith(probe, plans, forced: HighPerformance);
    mon.RunNow();
    Assert.Equal(new[] { HighPerformance }, plans.Applied);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test powerplan.slnx --filter PlanMonitorTests`
Expected: FAIL — deferral states/ctor wiring missing; current Pause early-return also fails the sensing assertion pattern.

- [ ] **Step 3: Implement**
  - `AppState`: add the two bools + signature parts.
  - `PlanMonitor.RunPass`: remove the early `return` sensing gap — always list plans, read active, build snapshot (all Task 3 members), update `BatteryLatch` state field, resolve with config battery/process + `forcedReason: _state.ForcedReason` (Task 10 adds the setter; read it if present in this task's state change — add the `ForcedReason` property here with signature part to avoid rework).
  - Gate: if blocked && !target.Forced → set deferral flags on state, log once, `NotifyIfChanged()`, return without apply. Clear flags when conditions clear.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter "PlanMonitorTests|AppStateTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/Services/AppState.cs src/PowerPlanSwitcher/Services/PlanMonitor.cs tests/PowerPlanSwitcher.App.Tests/PlanMonitorTests.cs tests/PowerPlanSwitcher.App.Tests/AppStateTests.cs
git commit -m "feat: sensing-always monitor passes with energy saver and policy deferral"
```

### Task 7: External-change attribution

**Files:**
- Modify: `src/PowerPlanSwitcher/Services/PlanMonitor.cs`
- Test: `tests/PowerPlanSwitcher.App.Tests/PlanMonitorTests.cs`

**Interfaces:**
- Consumes: Task 6 pass structure, `SwitchRecord`, `AppState.AddHistory`.
- Produces: monitor fields `_lastSelfApplied : Guid?`, `_lastSeenActive : Guid?`; on each pass after reading active plan, before applying: if `_lastSeenActive != null && active.Guid != _lastSeenActive && active.Guid != _lastSelfApplied` → `AddHistory(new SwitchRecord(now, active.Name, snapshotActivity, snapshotSource, "external change", false))` and log `external plan change: {name}`. Self-applies update both fields. First pass only baselines.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void ExternalChange_IsRecordedOnceWithReason()
{
    var mon = MonitorWith(new FakeProbe(), new FakePlans(active: Balanced));
    mon.RunNow(); // baseline
    mon.Plans.SetActiveExternally(HighPerformance);
    mon.RunNow();
    var rec = Assert.Single(mon.State.History, h => h.Reason == "external change");
    Assert.Equal("High Performance", rec.PlanName);
    mon.RunNow();
    Assert.Single(mon.State.History, h => h.Reason == "external change"); // not duplicated
}
[Fact]
public void OwnApply_IsNotRecordedAsExternal()
{
    var probe = new FakeProbe { IdleMinutes = 10 };
    var plans = new FakePlans(active: Balanced);
    var mon = MonitorWith(probe, plans);
    mon.RunNow(); // applies Power saver per matrix
    Assert.DoesNotContain(mon.State.History, h => h.Reason == "external change");
}
```

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test powerplan.slnx --filter PlanMonitorTests`
Expected: FAIL — no external records produced.

- [ ] **Step 3: Implement** the two monitor fields + detection block exactly as in Interfaces; update `_lastSelfApplied` only on successful `TryApply`.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter PlanMonitorTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/Services/PlanMonitor.cs tests/PowerPlanSwitcher.App.Tests/PlanMonitorTests.cs
git commit -m "feat: attribute external power plan changes in history"
```

### Task 8: Keep-awake service, state, and monitor expiry

**Files:**
- Create: `src/PowerPlanSwitcher.Core/AwakeMode.cs`
- Create: `src/PowerPlanSwitcher/Services/IAwakeService.cs`
- Create: `src/PowerPlanSwitcher/Services/AwakeService.cs`
- Modify: `src/PowerPlanSwitcher/Services/AppState.cs`, `src/PowerPlanSwitcher/Services/PlanMonitor.cs`
- Test: `tests/PowerPlanSwitcher.App.Tests/AppStateTests.cs`, `tests/PowerPlanSwitcher.App.Tests/PlanMonitorTests.cs`

**Interfaces:**
- Consumes: Task 6 pass structure.
- Produces:
  - Core: `enum AwakeMode { Off, Indefinite, Timed }`
  - `IAwakeService.Apply(bool keepAwake, bool keepScreenOn)`; `AwakeService` P/Invokes `kernel32 SetThreadExecutionState` with `ES_CONTINUOUS=0x80000000`, `ES_SYSTEM_REQUIRED=0x1`, `ES_DISPLAY_REQUIRED=0x2`; release = `ES_CONTINUOUS` alone. Never throws.
  - `AppState.AwakeMode`, `AwakeUntil : DateTimeOffset?`, `KeepScreenOn : bool` (all in signature); `SetAwake(AwakeMode, DateTimeOffset?, bool keepScreenOn)`, `ClearAwake()`, `IsAwakeExpired(DateTimeOffset) -> bool`.
  - `PlanMonitor` ctor gains trailing optional `IAwakeService? awake = null` (defaults to `new AwakeService()`); every pass: expire timed awake (`ClearAwake` + log `keep-awake ended`) then `Apply(mode != Off, KeepScreenOn)`.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void TimedAwake_ExpiresAndReleases()
{
    var awake = new FakeAwake();
    var mon = MonitorWith(new FakeProbe(), new FakePlans(active: Balanced), awake: awake,
        now: () => new DateTimeOffset(2026, 12, 9, 22, 0, 0, TimeSpan.Zero));
    mon.State.SetAwake(AwakeMode.Timed, new DateTimeOffset(2026,12,9,21,0,0,TimeSpan.Zero), keepScreenOn: true);
    mon.RunNow();
    Assert.Equal(AwakeMode.Off, mon.State.AwakeMode);
    Assert.False(awake.LastKeepAwake); // released on expiry
}
```

(`FakeAwake` records every `Apply` call's `keepAwake` argument in `LastKeepAwake`.)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test powerplan.slnx --filter "AppStateTests|PlanMonitorTests"`
Expected: FAIL — awake types/members missing.

- [ ] **Step 3: Implement** exactly per Interfaces. `SetAwake(Indefinite, _)` stores null until; `Timed` requires until > now else Off.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter "AppStateTests|PlanMonitorTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher.Core/AwakeMode.cs src/PowerPlanSwitcher/Services/IAwakeService.cs src/PowerPlanSwitcher/Services/AwakeService.cs src/PowerPlanSwitcher/Services/AppState.cs src/PowerPlanSwitcher/Services/PlanMonitor.cs tests/PowerPlanSwitcher.App.Tests/AppStateTests.cs tests/PowerPlanSwitcher.App.Tests/PlanMonitorTests.cs
git commit -m "feat: session keep-awake mode with timed expiry"
```

### Task 9: Hidden-template plan duplication (API, service, view-model)

**Files:**
- Modify: `src/PowerPlanSwitcher.Core/WellKnownPlans.cs` (add `UltimatePerformance`)
- Modify: `src/PowerPlanSwitcher/Platform/PowerPlanApi.cs` (add `TryDuplicatePlan`)
- Modify: `src/PowerPlanSwitcher/Services/IPowerPlanService.cs`, `src/PowerPlanSwitcher/Services/PowerPlanService.cs` (locate file via `IPowerPlanService` implementations)
- Modify: `src/PowerPlanSwitcher/Settings/SettingsViewModel.cs`
- Test: `tests/PowerPlanSwitcher.App.Tests/SettingsViewModelTests.cs`

**Interfaces:**
- Consumes: `WellKnownPlans` templates incl. new Ultimate `e9a42b02-d5df-448d-aa00-03f14749eb61`.
- Produces:
  - `PowerPlanApi.TryDuplicatePlan(Guid templateGuid) -> Guid?` via `powrprof PowerDuplicateScheme(ref Guid source, ref Guid dest)` with `dest = Guid.NewGuid()`; null on any non-success/exception; never throws.
  - `IPowerPlanService.TryDuplicatePlan(Guid) -> Guid?`
  - `WellKnownPlans.AllTemplates : IReadOnlyList<Guid>` + `IsWellKnownTemplate(Guid) -> bool` + `RequiresConfirmation(Guid) -> bool` (High/Ultimate true).
  - VM: `Guid? MissingTemplate { get; }` (first configured holder referencing an absent template; holders = 4 cells + battery plan + process plan), `bool CanCreateMissingPlan`, `bool CreateMissingPlan() -> bool` — duplicates `MissingTemplate`, repoints every holder equal to it, refreshes plans, save-immediately via existing config save path; false when service returns null. VM ctor gains optional `IPowerPlanService? plans = null` defaulting to the concrete service (builder locates current construction).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void CreateMissingPlan_RepointsAllHoldersOnce()
{
    var svc = new FakePlanService(duplicateResult: NewGuid1);
    var vm = VmWith(svc, configure: c => { c.Rules.AcActive = WellKnownPlans.HighPerformance; c.Battery.Plan = WellKnownPlans.HighPerformance; });
    Assert.True(vm.CanCreateMissingPlan);
    Assert.True(vm.CreateMissingPlan());
    Assert.Equal(NewGuid1, vm.State.Config.Rules.AcActive);
    Assert.Equal(NewGuid1, vm.State.Config.Battery.Plan);
    Assert.Equal(1, svc.DuplicateCalls);
}
[Fact]
public void CreateMissingPlan_DuplicateFailureChangesNothing()
{
    var svc = new FakePlanService(duplicateResult: null);
    var vm = VmWith(svc, configure: c => c.Rules.AcActive = WellKnownPlans.HighPerformance);
    Assert.False(vm.CreateMissingPlan());
    Assert.Equal(WellKnownPlans.HighPerformance, vm.State.Config.Rules.AcActive);
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test powerplan.slnx --filter SettingsViewModelTests`
Expected: FAIL — members/service method missing.

- [ ] **Step 3: Implement** per Interfaces. `PowerDuplicateScheme` P/Invoke signature: `uint PowerDuplicateScheme(ref Guid sourceSchemeGuid, ref Guid destinationSchemeGuid)` in powrprof.dll (verify against Microsoft docs page `winbase/nf-winbase-powerduplicatescheme` during implementation).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter SettingsViewModelTests`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher.Core/WellKnownPlans.cs src/PowerPlanSwitcher/Platform/PowerPlanApi.cs src/PowerPlanSwitcher/Services/IPowerPlanService.cs src/PowerPlanSwitcher/Services/PowerPlanService.cs src/PowerPlanSwitcher/Settings/SettingsViewModel.cs tests/PowerPlanSwitcher.App.Tests/SettingsViewModelTests.cs
git commit -m "feat: create missing built-in plans from templates with repointing"
```

### Task 10: Hotkey cycling (sticky forced) + opt-in switch notifications

**Files:**
- Modify: `src/PowerPlanSwitcher/App.xaml.cs` (hidden hotkey host window, `WM_HOTKEY`, toggle wiring, `ForcedReason`)
- Modify: `src/PowerPlanSwitcher/Services/AppState.cs` (`ForcedReason` produced by Task 6; set here)
- Modify: `src/PowerPlanSwitcher/Services/TrayIconManager.cs` (notify-on-own-switch in `Refresh`)
- Test: `tests/PowerPlanSwitcher.App.Tests/TrayNotificationTests.cs` (new, pure helper)

**Interfaces:**
- Consumes: Task 6 `AppState.ForcedReason`, `RulesEngine.Resolve(..., forcedReason:)`, Task 4 `Config.HotkeyEnabled`/`NotificationsEnabled`, existing `SetForcedPlan(Guid?)` at `App.xaml.cs:348`.
- Produces:
  - `SetForcedPlan(Guid? plan, string? reason = null)` sets `ForcedReason = reason` (tray Force passes null → engine falls back to idle reason; hotkey passes `"hotkey"`).
  - Hidden host window created at startup (never shown), `HwndSource.AddHook` for `WM_HOTKEY (0x0312)`, `RegisterHotKey(hwnd, 1, MOD_CONTROL|MOD_ALT|MOD_NOREPEAT (0x0002|0x0001|0x4000), (uint)'P')`; register/unregister idempotently on toggle + startup when enabled; failure → `LastProblem` via existing problem path, no crash. On hotkey: next plan after current active in `State.Plans` (wrap) → `SetForcedPlan(next, "hotkey")`.
  - Static pure helper `TrayNotification.ShouldNotify(SwitchRecord? latest, bool enabled, DateTimeOffset? lastNotifiedAt) -> bool` in `TrayIconManager.cs` (or its own file): true iff enabled, latest != null, latest.Reason != "external change", and latest.At != lastNotifiedAt. `Refresh` balloons `"{PlanName} — {Reason}"` (5s, Info) when true and updates the marker.

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void Notify_OnlyOwnNewSwitchWhenEnabled()
{
    var rec = new SwitchRecord(Now, "Balanced", Activity.Active, PowerSource.Ac, "user active", false);
    Assert.True(TrayNotification.ShouldNotify(rec, true, null));
    Assert.False(TrayNotification.ShouldNotify(rec, false, null));
    Assert.False(TrayNotification.ShouldNotify(rec with { Reason = "external change" }, true, null));
    Assert.False(TrayNotification.ShouldNotify(rec, true, Now));
}
```

- [ ] **Step 2: Run test to verify it fails**

Run: `dotnet test powerplan.slnx --filter TrayNotificationTests`
Expected: FAIL — helper missing.

- [ ] **Step 3: Implement** helper + hotkey host + notification wiring exactly per Interfaces. Dispose: unregister hotkey + remove hook on exit (follow existing `ExitApp` cleanup pattern).

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter TrayNotificationTests` and `dotnet build powerplan.slnx`
Expected: PASS / build succeeds. Manual: enable hotkey, press Ctrl+Alt+P twice (plan cycles + sticks), disable toggle (chord inert).

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/App.xaml.cs src/PowerPlanSwitcher/Services/AppState.cs src/PowerPlanSwitcher/Services/TrayIconManager.cs tests/PowerPlanSwitcher.App.Tests/TrayNotificationTests.cs
git commit -m "feat: sticky hotkey plan cycling and opt-in switch notifications"
```

### Task 11: Settings UI — Context group, deferral/missing-plan status, tray keep-awake menu

**Files:**
- Modify: `src/PowerPlanSwitcher/Settings/SettingsViewModel.cs` (Context props, deferred/missing status props)
- Modify: `src/PowerPlanSwitcher/Settings/SettingsWindow.xaml` (Context group; Recent Changes reason text; missing-plan create button)
- Modify: `src/PowerPlanSwitcher/Settings/SettingsWindow.xaml.cs` (confirmation dialog for High/Ultimate before `CreateMissingPlan()`)
- Modify: `src/PowerPlanSwitcher/Services/TrayIconManager.cs` (keep-awake submenu + events)
- Modify: `src/PowerPlanSwitcher/App.xaml.cs` (wire `AwakeRequested` → `State.SetAwake(...)` + `Monitor.RunNow()`)
- Test: `tests/PowerPlanSwitcher.App.Tests/SettingsViewModelTests.cs`

**Interfaces:**
- Consumes: Tasks 4–10 (config props, VM missing-plan API, `AppState` awake/deferral, tray events pattern `PauseRequested`).
- Produces on VM: `BatteryEnabled`, `BatteryLowPercent` (int, clamped via settings), `SelectedBatteryPlan`, `ProcessRuleEnabled`, `ProcessRuleName`, `SelectedProcessPlan`, `NotificationsEnabled`, `HotkeyEnabled` (all save-immediately through `Config` following existing setter patterns e.g. `ScanIntervalSeconds`); `bool IsDeferred`, `string DeferredText` (`"Energy saver is on — automatic switching is paused."` / policy equivalent / `""`); missing-plan props from Task 9.
- Produces on tray: `event Action<AwakeMode, TimeSpan?, bool>? AwakeRequested;` menu items “Keep awake for 1 hour”, “Keep awake until restart”, “Don’t keep awake”, checkable “Keep screen on”; checked state refreshed in `Refresh()` (Timed/Indefinite check logic mirrors Pause items).

- [ ] **Step 1: Write the failing tests**

```csharp
[Fact]
public void BatterySettings_SaveImmediatelyToConfig()
{
    var vm = Vm();
    vm.BatteryEnabled = true; vm.BatteryLowPercent = 25;
    Assert.True(vm.State.Config.Battery.Enabled);
    Assert.Equal(25, vm.State.Config.Battery.LowPercent);
}
[Fact]
public void DeferredText_ExplainsEnergySaver()
{
    var vm = Vm(); vm.State.EnergySaverDeferred = true; vm.RefreshNowIfExposed();
    Assert.True(vm.IsDeferred);
    Assert.Contains("Energy saver", vm.DeferredText);
}
```

(Adapt `RefreshNowIfExposed` to the VM's existing state-change refresh entry point used by other tests.)

- [ ] **Step 2: Run tests to verify they fail**

Run: `dotnet test powerplan.slnx --filter SettingsViewModelTests`
Expected: FAIL — properties missing.

- [ ] **Step 3: Implement**
  - VM props per Interfaces (plan pickers reuse `PowerPlanOption`/`OptionFor` patterns).
  - XAML: new “Context” card after the idle card following existing card markup: battery toggle + percent field + plan picker (reuse scan-interval field style), process toggle + name text field + plan picker, notifications toggle, hotkey toggle with static hint “Ctrl+Alt+P”. Recent Changes item template adds reason `TextBlock` bound via `SwitchRecord.Summary` change from Task 1 (verify template at `SettingsWindow.xaml:405-430` and bind reason without breaking layout).
  - Missing-plan area: button visible when `CanCreateMissingPlan`, text “Create missing plan”, click → if `WellKnownPlans.RequiresConfirmation(MissingTemplate)` show themed confirmation dialog naming heat/drain trade-off → `CreateMissingPlan()`.
  - Deferred notice line in status card bound to `DeferredText`, visible when `IsDeferred`.
  - Tray keep-awake submenu + App wiring per Interfaces. All new controls: themed styles, `AutomationProperties.Name`, access keys where the surrounding pattern uses them.

- [ ] **Step 4: Run tests to verify they pass**

Run: `dotnet test powerplan.slnx --filter SettingsViewModelTests` and `dotnet build powerplan.slnx`
Expected: PASS / build succeeds. Manual: open settings, toggle each Context control (config file updates immediately in `%LocalAppData%\PowerPlanSwitcher\settings.json`), tray keep-awake 1 hour → PC stays awake, expiry releases.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/Settings/SettingsViewModel.cs src/PowerPlanSwitcher/Settings/SettingsWindow.xaml src/PowerPlanSwitcher/Settings/SettingsWindow.xaml.cs src/PowerPlanSwitcher/Services/TrayIconManager.cs src/PowerPlanSwitcher/App.xaml.cs tests/PowerPlanSwitcher.App.Tests/SettingsViewModelTests.cs
git commit -m "feat: context settings group, deferral notice and tray keep-awake"
```

### Task 12: Release 0.4.0 — version, changelog, README, manual checklist

**Files:**
- Modify: `src/PowerPlanSwitcher/PowerPlanSwitcher.csproj:19-21` (Version/AssemblyVersion/FileVersion → 0.4.0)
- Modify: `src/PowerPlanSwitcher/Services/AppInfo.cs:13` (fallback `"0.4.0"`)
- Modify: `CHANGELOG.md`, `README.md` (What it does, Settings, Configuration example, Manual checklist)

**Interfaces:**
- Consumes: Tasks 1–11 behaviour.
- Produces: version 0.4.0 everywhere; docs describing battery rule, process rule, keep-awake, hotkey, notifications, deferral states, missing-plan creation; manual checklist items 18–25 for the new behaviours (threshold trip/release hysteresis, charging gate, process rule by name, Energy Saver deferral, external change record, create-template flow incl. confirmation, keep-awake expiry, hotkey cycle + unregister, notification on/off).

- [ ] **Step 1: Write the failing check**

```powershell
Select-String -Path src\PowerPlanSwitcher\PowerPlanSwitcher.csproj -Pattern '<Version>0.4.0</Version>'
```
Expected before edit: no match.

- [ ] **Step 2: Run to verify it fails** (command above).

- [ ] **Step 3: Implement** version bumps + docs updates exactly per Interfaces. Config example in README gains `battery`/`processRule` sections matching Task 4 defaults.

- [ ] **Step 4: Verify**

Run: `dotnet test powerplan.slnx` and `dotnet build powerplan.slnx -c Release`
Expected: all tests PASS (full suite, first run at this task), Release build succeeds.

- [ ] **Step 5: Commit**

```bash
git add src/PowerPlanSwitcher/PowerPlanSwitcher.csproj src/PowerPlanSwitcher/Services/AppInfo.cs CHANGELOG.md README.md
git commit -m "release: 0.4.0 context triggers, trust layer and docs"
```

## Decision Log

- One release sequenced P0→P1 (user choice over two releases / core-first UI-last).
- Paused/deferred passes keep sensing; only automatic application gated (builder-check call).
- Hotkey = sticky forced plan, reason `hotkey`; enabled-but-incomplete rules inert; missing-template creation proactive + repoint-all (builder-check calls).
- Single process rule, fixed hotkey chord, no persisted history/awake state, keep-screen-on as tray toggle — scope limits from spec non-goals.

## Self-Review

- Spec coverage: P0-1 Task 1+11, P0-2 Task 7, P0-3 Tasks 2/3/6/11, P0-4 Task 9+11, P0-5 Tasks 3/6/11, P1-6 Tasks 2/4/5/11, P1-7 Tasks 2/3/5, P1-8 Tasks 2/4/5/11, P1-9 Tasks 8/11, P1-10 Tasks 4/10/11, versioning/docs Task 12. No gaps.
- Review Focus items each pinned: unknown battery (Tasks 2/5), incomplete rules (Task 5), force-under-deferral (Task 6), external-under-pause (Task 7 baseline rule), duplicate-failure (Task 9).
- Type consistency: `BatteryLatch.Next`, `Resolve` params, `State.SetAwake`, `TryDuplicatePlan`, `MissingTemplate/CreateMissingPlan`, `TrayNotification.ShouldNotify` defined once in Interfaces and reused verbatim later.
