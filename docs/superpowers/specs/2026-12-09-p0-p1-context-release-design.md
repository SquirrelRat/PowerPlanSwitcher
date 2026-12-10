# P0+P1 Context Release (0.4.0) — Design

Date: 2026-12-09
Status: Draft for approval
Source: deep-research report `reports/en/PowerPlanSwitcher- Demand Points to Context-Aware Automation, Not More Manual Switching-20261209-230334.md` (skill 6.0.0), chapters 6, 4, 8, 9.

## Intent

Ship every P0 (trust) and P1 (context) item from the report in one release, sequenced P0 → P1 internally. The app today automates a 4-cell AC/battery × active/idle matrix; this release makes those switches explainable and adds battery-level, charging-state, and process-presence context — without silent or policy-fighting behaviour.

## Goals

P0:
1. Reason-labelled switch history — Recent Changes shows the trigger reason, not just plan/activity/source.
2. External-change attribution — a plan change the app did not make is recorded as “External”, not absorbed silently.
3. Energy Saver deferral — while Windows Energy Saver is on, automatic rules defer and the status card says so (informational, not an error).
4. Hidden built-in plan duplication — on Modern Standby machines where a well-known plan template is not enumerated, offer to duplicate it (confirmation required for High/Ultimate Performance).
5. Managed-device detection — if a power-plan policy is enforced, automatic switching defers and the status card explains; rule cells that cannot take effect are not presented as working.

P1:
6. Battery-level threshold — below a user-set percentage on battery, switch to a chosen low-battery plan; restore the normal target above threshold + hysteresis.
7. Charging-state awareness — snapshot distinguishes charging vs plugged-in-not-charging; used for threshold gating and reason text. No new matrix dimension.
8. Process-presence rule — one optional rule: when a named process is running, its plan wins over the matrix.
9. Keep-awake mode — session-only (indefinite / timed / until-restart) via `SetThreadExecutionState`, without changing the plan; optional keep-screen-on.
10. Hotkey cycling + opt-in switch notifications — toggleable fixed chord (Ctrl+Alt+P) cycles plans; optional tray notification on own switches, default off.

## Non-goals

- P2 items: per-app foreground profiles, per-game launch profiles, CLI (`pps`).
- Multiple process rules (exactly one in this release).
- Persisting switch history or keep-awake state across restarts (history stays in-memory as today; daily logs remain the durable record).
- Hotkey chord picker UI (fixed chord + toggle only).
- Charge-limit enforcement, registry hacks to expose plans, overriding Group Policy or Energy Saver.
- Config schema version bump: new sections are additive with safe defaults; unknown-field preservation (`ExtensionData`) already protects downgrades.

## Constraints (from existing code)

- .NET 8 WPF (`net8.0-windows`), single DispatcherTimer on the UI thread in `PlanMonitor`; no cross-thread state.
- Probe pattern: `ISystemProbe` members never throw; new members follow it. Pure classification logic lives in Core testable without Windows (precedent: `PowerSourceClassifier`).
- `PlanTarget.Reason` and `SwitchRecord.Reason` already exist; `IdleEvaluator` reasons are the vocabulary precedent. UI `Summary` currently omits Reason.
- `SystemPowerStatus` in `SystemProbe` already carries `BatteryLifePercent`, charging flag (BatteryFlag bit 0), and Energy Saver flag (SystemStatusFlag bit 0) — currently unused. Battery percent 255 = unknown.
- Precedence today: Force > Pause > matrix. New layers must state precedence explicitly (below).
- Settings save immediately on change; new controls follow the same pattern, themed controls, accessible names, visible focus.
- Tests: `PowerPlanSwitcher.Core.Tests` + `PowerPlanSwitcher.App.Tests`, run via `dotnet test powerplan.slnx` (SDK 9.0.200+).

## Approaches considered

1. **Two releases (P0 as 0.3.x, then P1 as 0.4.0)** — safest sequencing, trust features ship sooner; rejected by user choice in favour of one release, and it touches the settings schema/UI twice.
2. **One release, sequenced internally (chosen)** — single version bump/changelog; tasks ordered P0 then P1 so the branch stays buildable at every stage. Trade-off: nothing new is usable until the whole batch finishes.
3. **Core logic first, settings UI after** — rules/probes land behind tray/config first, window polish last; rejected: risks a half-polished UI and doubles settings-surface review.

## Design

### Precedence (highest first)

Force plan → Pause → Energy Saver / policy deferral → battery-low → process-presence → 4-cell matrix.

Force is an explicit user action and still applies during Energy Saver/policy deferral (the OS may refuse; read-back verification already reports failure honestly). Pause and deferrals block all automatic layers.

Decisions from builder check (designer's calls, 2026-12-09):
- Hotkey cycling is sticky: it sets the session forced plan (clearing Pause, journalled via the normal monitor pass with reason `hotkey`), identical to tray Force. A one-shot apply would be reverted by the next pass.
- Paused/deferred passes keep sensing: probes, active-plan reads, external-change attribution, keep-awake expiry, and battery-hysteresis state all continue; only automatic plan *application* is gated. `RunPass` must be restructured accordingly (today Pause returns before any reads).
- Missing-template creation is proactive: triggered whenever any holder (4 matrix cells, battery plan, process plan) references an absent well-known template; one creation duplicates the template once and repoints every holder referencing that GUID.
- Enabled-but-incomplete rules are inert: battery/process enabled with null plan (or empty process name) falls through to the next precedence layer; it never shadows lower layers.

### Snapshot & probe (P0-3, P1-6/7/8 foundation)

- Extend `SystemSnapshot` with: `BatteryPercent` (int?, null when 255/unreadable), `IsCharging` (bool), `EnergySaverOn` (bool), `RunningProcesses` (IReadOnlySet<string>, lower-case exe names without extension).
- `ISystemProbe` gains `GetBatteryPercent()`, `IsCharging()`, `IsEnergySaverOn()`, `GetRunningProcessNames()`, `IsPlanPolicyEnforced()`. One `GetSystemPowerStatus` read per pass is preferred over the current repeated calls if the refactor stays small; otherwise keep call pattern.
- Pure helpers in Core (unit-tested): classify battery percent (255 → null), charging (flag bit 0, no-battery flag 128 → false), saver (flag bit 0). Process names normalised lower-case, `.exe` stripped.
- Policy detection: read the enforcing policy registry value(s) for “Select an active power plan” under the Power Management policies key; absence = not enforced. Builder must verify exact key/value from Microsoft documentation during planning and encapsulate it so a wrong key fails safe (not enforced) rather than blocking users.

### RulesEngine (P1-6, P1-8)

- New inputs: battery settings, process rule, snapshot fields.
- Battery-low: enabled && PowerSource == Battery && !IsCharging && BatteryPercent <= threshold → low plan, reason `battery {pct}% (threshold {threshold}%)`. Hysteresis: once triggered, holds until percent >= threshold + 5 or AC/charging; implemented in the monitor/state (snapshot has no memory) — builder chooses the smallest stateful home and tests it.
- Process: enabled && RunningProcesses contains normalised configured name → its plan, reason `{process} running`.
- Deferrals (Energy Saver/policy) are resolved at monitor level like Pause (status text differs), not inside `RulesEngine.Resolve`, keeping the pure engine focused on plan choice. Builder may invert this only with a stated reason in the plan.
- Null/unknown battery percent never triggers battery-low and never blocks the matrix.

### Monitor & state (P0-1, P0-2, P0-3, P0-5, P1-9)

- Journal reasons: enriched `Reason` strings flow into `SwitchRecord`; `Summary` includes reason; Recent Changes item shows reason (wrapping, accessible name unchanged).
- External attribution: monitor remembers last self-applied plan GUID. If the active GUID differs from (a) the last self-applied GUID and (b) the current target, and it changed since last pass without our apply, append a `SwitchRecord` with plan = active plan, reason `external change`, Forced = false. First pass after startup only baselines (no record). History cap stays 20.
- Deferral states: `AppState` gains `EnergySaverDeferred` / `PolicyEnforced` bools included in `GetChangeSignature()`; status card shows one informational line. Deferral behaves like Pause for automatic layers: no apply, no problem error, log once on transition.
- Keep-awake: `AppState` session state (mode + until + keepScreenOn), `IAwakeService` wrapping `SetThreadExecutionState` (ES_CONTINUOUS | ES_SYSTEM_REQUIRED, plus ES_DISPLAY_REQUIRED when keep-screen-on). Applied/released on the UI thread each pass (idempotent), released on mode off/expiry. Tray submenu mirrors Pause: “Keep awake for 1 hour”, “Keep awake until restart”, “Don’t keep awake”, plus keep-screen-on check item. Not persisted.

### Hidden-plan duplication (P0-4)

- `WellKnownPlans` adds Ultimate Performance template GUID `e9a42b02-d5df-448d-aa00-03f14749eb61`.
- `PowerPlanApi` adds `PowerDuplicateScheme` P/Invoke; `IPowerPlanService.TryDuplicatePlan(templateGuid)` returns the new GUID or null, never throws to UI.
- UI: whenever any holder (matrix cell, battery plan, or process plan) references a well-known template GUID absent from Plans, the status card / missing-plan area offers “Create plan” (accessible name, keyboard reachable). High/Ultimate require a confirmation dialog naming the heat/drain trade-off. After duplication, refresh plans, repoint every holder referencing that template GUID at the new GUID, save immediately. Non-template missing GUIDs keep today’s “pick another plan” behaviour.

### Process rule & battery settings (P1-6, P1-8 config/UI)

- Config sections (additive, root `ExtensionData` pattern, nested extension data like `IdleSettings`):
  - `BatteryRuleSettings { Enabled=false; LowPercent=30 clamped 5..95; Guid? Plan }`
  - `ProcessRuleSettings { Enabled=false; string ProcessName=""; Guid? Plan }`
  - `NotificationsEnabled=false`, `HotkeyEnabled=false` scalars on `AppConfig`.
- Settings window gains a “Context” group: battery-low toggle + percent field + plan picker; process toggle + name field + plan picker; notifications toggle; hotkey toggle with fixed-chord note. All save immediately, themed, accessible names.
- Defaults are all off/empty: upgrading changes no behaviour except P0 display/deferral states. Process name matching is exact, case-insensitive, extension-insensitive.

### Hotkey & notifications (P1-10)

- Hotkey: `RegisterHotKey` on the existing tray/settings window handle (builder locates the right HWND owner), idempotent register/unregister on toggle, `WM_HOTKEY` cycles active → next enumerated plan (wrapping) and sets it as the sticky session forced plan (clearing Pause), so the switch journals through the normal monitor pass with reason `hotkey`. Registration failure (chord taken) surfaces as a status problem, never a crash.
- Notifications: own switches only, `NotifyIcon` balloon via existing tray component (builder locates it), text = plan name + reason, only when `NotificationsEnabled`. External changes do not notify by default.

### Versioning & docs

- Version 0.4.0 (builder locates version sources), CHANGELOG entry grouped P0/P1, README settings/features section updated, manual checklist extended for: battery threshold trip/release, process rule, Energy Saver deferral, external change, missing-template creation, keep-awake expiry, hotkey cycle, notification toggle.

## Left to the builder

- Exact policy registry key/value verification (fail-safe encapsulation above).
- Hysteresis state home and keep-awake service seam shape.
- HWND owner for `RegisterHotKey` and tray balloon call site.
- Whether `GetSystemPowerStatus` is read once per pass (preferred if diff stays small).
- Test seams for `PlanMonitor` (fake probe/service exist? extract pure helpers where missing).

## Risks

- Policy-enforcement detection keyed wrong → permanent deferral for everyone. Mitigated by fail-safe default and manual checklist on a non-managed machine.
- Process polling cost on the 2-second UI timer. Mitigated by name-only enumeration; builder measures nothing fancy, keeps code simple.
- Settings window growth: three new groups could crowd the existing layout; builder follows existing card/section patterns and screenshots-check sizes.
