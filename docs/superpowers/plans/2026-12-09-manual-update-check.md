# Manual Check for Updates (0.4.1) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task (default: inline, one context, TDD per task, one combined final review). Use superpowers:subagent-driven-development only when the partner explicitly asks for per-task review gates or the plan is too long for one context. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a manual "Check for updates" action (Settings button + tray item) that forces an immediate check bypassing the 24-hour gate, with visible checking/up-to-date feedback.

**Architecture:** `UpdateService.CheckAsync(bool force = false)` — force skips the 24h gate and the toggle gate (explicit user click), still stamps last-check. `AppState.UpdateChecking` disables the button and is in the change signature. Settings VM exposes `CanCheckUpdates` + `CheckNow()` via an `Action` callback wired in `SettingsWindow` to `App.RunUpdateCheckAsync(force: true)`; tray raises `CheckUpdateRequested` the same way.

**Tech Stack:** C# / .NET 8 WPF, xUnit. Build/test with the user-local SDK: `%LOCALAPPDATA%\dotnet-sdk\dotnet.exe` with `DOTNET_ROLL_FORWARD=LatestMajor`, `-c Release` (a 0.3.1 Debug instance may be running from the Debug output).

**Spec:** Approved short design in chat, 2026-12-09 (manual click = explicit consent; auto check unchanged).

## Global Constraints

- Automatic check behaviour unchanged: respects `CheckForUpdates` toggle and the 24h `MinimumCheckInterval` gate.
- Manual (forced) check: bypasses both gates, stamps last-check time, sets `UpdateStatus` progress/result text, never throws, single-flight (second click while checking is a no-op).
- Existing install flow untouched: found update → `PendingUpdate` → existing Install button.
- Version 0.4.1 (csproj three fields + `AppInfo` fallback + CHANGELOG + README version line).
- Work directly on `main` (no feature branch, per user). One commit per task.

## Review Focus

- Toggle OFF + manual click: checks (explicit consent) — pinned in Task 1.
- Toggle OFF + auto check: still no network — pinned in Task 1.
- Recent last-check + forced: fetches; recent + auto: no fetch — pinned in Task 1.
- Double-click/manual spam while checking: single-flight, button disabled via `CanCheckUpdates` — pinned in Tasks 1–2.
- Up-to-date result leaves a visible status ("You're up to date.") instead of silence — pinned in Task 1.

---

### Task 1: UpdateService forced check + checking state

**Files:**
- Modify: `src/PowerPlanSwitcher/Services/UpdateService.cs` (`CheckAsync`)
- Modify: `src/PowerPlanSwitcher/Services/AppState.cs` (`UpdateChecking` + signature)
- Test: `tests/PowerPlanSwitcher.App.Tests/UpdateServiceTests.cs`

**Interfaces:**
- Consumes: existing `UpdateStateStore` (`Load().LastCheckUtc`, `Save(new UpdateState(now))`), `ReleaseFeed.Parse`, `UpdateVersion.IsNewer(tag, AppInfo.Version)`.
- Produces:
  - `Task CheckAsync(bool force = false)` — auto path identical to today when `force=false`. When `force=true`: skip toggle check and 24h gate; still `Save` last-check; set `UpdateStatus = "Checking for updates..."` + `UpdateChecking = true` on UI thread at start; clear `UpdateChecking` in all exits; up-to-date sets `UpdateStatus = "You're up to date."`; failure sets `"Could not check for updates."` (auto path keeps existing "will try again tomorrow." wording via force flag).
  - Single-flight: if already checking, return immediately.
  - `AppState.UpdateChecking : bool {get;set;}` included in `GetChangeSignature()`.

- [ ] **Step 1: Write failing tests** — add a `ReleaseHandler : HttpMessageHandler` returning release JSON (`tag_name`, `html_url`, assets `PowerPlanSwitcher.exe` + `.sha256` with `browser_download_url`) and counting requests; seed `UpdateState` last-check = now via `UpdateStateStore` in `_root`. Tests:
  - `CheckAsync_RecentLastCheck_AutoSkipsFetch` (force=false → 0 requests)
  - `CheckAsync_RecentLastCheck_ForceFetches` (force=true → 1 request, `PendingUpdate` set for tag `v9.9.9`)
  - `CheckAsync_ToggleOff_AutoSkipsButForceFetches`
  - `CheckAsync_ForceUpToDate_SetsStatus` (tag `v0.4.0` → `UpdateStatus == "You're up to date."`, `UpdateChecking == false`)
- [ ] **Step 2: Run to verify RED:** `dotnet test -c Release --filter UpdateServiceTests` → FAIL (no `force` overload / status).
- [ ] **Step 3: Implement** per Interfaces.
- [ ] **Step 4: Run to verify GREEN:** same command → PASS.
- [ ] **Step 5: Commit** `feat: forced manual update check with checking state`

### Task 2: Settings button + tray item wiring

**Files:**
- Modify: `src/PowerPlanSwitcher/Settings/SettingsViewModel.cs` (`CanCheckUpdates`, `CheckNow` callback)
- Modify: `src/PowerPlanSwitcher/Settings/SettingsWindow.xaml` (Check now button under toggle, disabled binding)
- Modify: `src/PowerPlanSwitcher/Settings/SettingsWindow.xaml.cs` (`OnCheckNow` → VM + save-free)
- Modify: `src/PowerPlanSwitcher/Services/TrayIconManager.cs` (`CheckUpdateRequested` event + menu item)
- Modify: `src/PowerPlanSwitcher/App.xaml.cs` (`RunUpdateCheckAsync(bool force = false)`, wire tray event, pass callback to VM via window construction)
- Test: `tests/PowerPlanSwitcher.App.Tests/SettingsViewModelTests.cs`

**Interfaces:**
- Consumes: Task 1 `CheckAsync(force)`, `AppState.UpdateChecking`.
- Produces:
  - VM: `bool CanCheckUpdates => !_state.UpdateChecking;` `void CheckNow()` invokes injected `Action? _checkNow` (ctor optional param `Action? checkNow = null`); `Action CheckNowRequested`? Keep single: VM ctor gains trailing optional `Action? checkNow = null`, `CheckNow()` calls it when `CanCheckUpdates`.
  - Window ctor gains forwarding: `SettingsWindow(state, monitor, saveConfig, installUpdate, checkNow)` — builder locates current construction in `App.xaml.cs` `ShowSettings` and passes `() => _ = RunUpdateCheckAsync(force: true)`.
  - Tray: `event Action? CheckUpdateRequested;` item “Check for updates” after Update item.

- [ ] **Step 1: Write failing tests:** `CanCheckUpdates_FalseWhileChecking` (set `state.UpdateChecking=true`, Refresh → false); `CheckNow_InvokesCallbackOnce` (fake callback count; disabled while checking → no invoke).
- [ ] **Step 2: RED** via `--filter SettingsViewModelTests`.
- [ ] **Step 3: Implement** per Interfaces. XAML button: `<Button Content="_Check now" Click="OnCheckNow" IsEnabled="{Binding CanCheckUpdates}" AutomationProperties.Name="Check for updates now" />` placed under the hint text in General card. `OnCheckNow` calls `_viewModel.CheckNow()` (no save needed).
- [ ] **Step 4: GREEN** + `dotnet build -c Release`.
- [ ] **Step 5: Commit** `feat: manual Check now button in settings and tray`

### Task 3: Release 0.4.1 docs + version

**Files:**
- Modify: `src/PowerPlanSwitcher/PowerPlanSwitcher.csproj` (0.4.1 trio), `src/PowerPlanSwitcher/Services/AppInfo.cs` (fallback), `CHANGELOG.md`, `README.md` (version line + Settings bullet).

- [ ] **Step 1: Failing check:** Select-String `<Version>0.4.1</Version>` → no match.
- [ ] **Step 2: Implement** version + changelog section `## 0.4.1` (manual check button) + README one bullet.
- [ ] **Step 3: Verify:** full `dotnet test powerplan.slnx -c Release` + `dotnet build powerplan.slnx -c Release` → PASS.
- [ ] **Step 4: Commit** `release: 0.4.1 manual update check`
