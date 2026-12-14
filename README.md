# Power Plan Switcher

A Windows tray app that switches the active power plan when you go idle, come
back, or unplug the charger.

Version 0.5.0.

## Download

From [Releases](../../releases) take either:

- `PowerPlanSwitcher-selfcontained.exe` bundles the runtime, so there is no
  .NET prerequisite: just run it. Winget installs this build (see
  `packaging/winget/`). It is a bigger download than the other exe.
- `PowerPlanSwitcher.exe` is small and is what the in-app updater uses. It
  needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0)
  for Windows x64 installed first.

Either way it stays in the notification area. Releases are currently
**unsigned**, so the first launch may show the SmartScreen prompt
("Windows protected your PC": choose *More info → Run anyway*). The in-app
updater verifies the Authenticode signature when one is present and refuses a
present-but-invalid signature; unsigned downloads install on their SHA-256
checksum alone (logged). Signing releases is planned.

## Screenshots

<p align="center">
  <img src="docs/images/settings-top.png?v=20261209" width="300" alt="Settings window showing status and the plan matrix">
  <img src="docs/images/settings-context.png?v=20261209" width="300" alt="Settings window showing the Context card with low-battery and process rules, notifications, and hotkey settings">
</p>
<p align="center">
  <img src="docs/images/log-pane.png?v=20261209" width="560" alt="Settings window with the log pane open beside it">
</p>
<p align="center">
  <img src="docs/images/tray-menu.png?v=20261209" width="260" alt="Tray menu with Check for updates, Automatic, Force plan, Pause, keep-awake, and Exit">
</p>

## What it does

- Watches input idle time (`GetLastInputInfo`), the screensaver
  (`SystemParametersInfo`), lock and unlock (`SystemEvents.SessionSwitch`), and
  the power source (`GetSystemPowerStatus`).
- Maps the four combinations of activity and power source to existing plans. By
  default, active on AC uses Balanced and the other three use Power saver.
- Applies the rules in Automatic mode. Pause stops switching for an hour or until
  the app restarts.
- Force plan pins any plan that exists on this PC, including custom plans, for
  the current session. It does not change the saved rules.
- Reads the active plan with `PowerGetActiveScheme`, switches with
  `PowerSetActiveScheme`, then reads it back to confirm. A missing plan or an
  unset cell leaves the current plan alone.
- Leaves the plan alone when Windows cannot report the power source. It does not
  guess AC.
- Shows the current mode, the last check time, recent switches, and any problem
  in the settings window. A failure is not left to a tray balloon alone.
- Shows why each switch happened in Recent Changes, and records plan changes
  it did not make (OEM utilities, policy, other tools) as external changes.
- Defers automatic switching while Windows Energy Saver is on or a power
  plan is enforced by Group Policy, and says so in the status card. A forced
  plan still applies.
- Can create a built-in plan that is missing on this PC (for example on
  Modern Standby laptops where only Balanced is listed) from its template,
  after a confirmation for the performance templates.
- Optional context rules (off by default): a low-battery plan at a chosen
  charge threshold, and plans while named programs run or are in the
  foreground (multiple prioritised rules).
- Optional tray keep-awake (1 hour or until restart, screen optional),
  optional Ctrl+Alt+P hotkey cycling, and optional switch notifications.
- On Windows 11, a tray **Power mode** submenu sets the Power Mode slider
  (Best efficiency / Balanced / Best performance) for the current power
  source, with a check mark on the active mode. The submenu is disabled on
  Windows 10, where those APIs do not exist. Power-mode settings are
  independent of power-plan switching and are never changed by the rules.
- Keeps one log file per day and shows them in a log pane.
- Checks GitHub once a day for a newer release and can update itself in one
  click. That is the app's only network call, and it can be turned off under
  General.

## Requirements

- Windows 10 or 11 on x64.
- [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) to
  run the release build. Newer desktop runtimes work too.
- To build: .NET SDK 9.0.200 or newer. The solution uses `powerplan.slnx`, and
  the .NET 8 SDK cannot read that format. .NET 10 works too.

## Build from source

```powershell
dotnet build powerplan.slnx
dotnet test powerplan.slnx
dotnet publish src/PowerPlanSwitcher/PowerPlanSwitcher.csproj -c Release
```

Publish writes one exe. Add `-p:SelfContained=true` for a portable build that
bundles the runtime; that is the `PowerPlanSwitcher-selfcontained.exe` release
asset, published by `.github/workflows/release.yml` alongside the
framework-dependent exe. The workflow also publishes the `.sha256` sidecar
files the updater and winget manifests use.

`global.json` requests SDK 9.0.200 and rolls forward, so a newer installed SDK
also works.

## Settings

- Start with Windows is off on a new install. Turn it on under General.
- At startup the app lines the Start with Windows registry entry up with this
  setting: it rewrites the entry if the exe moved and removes a leftover entry
  when the setting is off.
- Changes save as soon as you make them.
- Show log opens a pane beside the settings. It lists one file per day, refreshes
  the selected file while Live is on, and has buttons to open the file or folder
  and copy the text.
- The pane follows the newest line unless you scroll up.
- Check for updates is on by default. When a newer release is out, the
  status card and the tray menu offer Update. The download is checked against
  the published checksum before anything is replaced, then the app swaps
  itself and restarts.
- Check now (General, or the tray's Check for updates item) runs a check
  immediately instead of waiting for the daily one, and reports checking,
  up to date, or a failure in the status card.
- Copy diagnostics puts the version, OS, runtime, plan list, settings and log
  paths, the last problem, and 40 log lines on the clipboard. Nothing leaves the
  PC.
- A plan that is no longer installed shows as Missing plan. Pick another plan or
  Not set. When a referenced built-in plan (Balanced, Power saver, High
  performance, Ultimate Performance) is missing, a Create missing plan button
  duplicates its template, asks for confirmation first for the performance
  templates, and points every rule that referenced it at the new plan.
- Under Context: an optional low-battery plan (on battery and not charging,
  at or below a 5-95% threshold; releases 5 points above it), optional process
  rules (plans while named programs run or are in the foreground, in list
  order), and an optional schedule window (from/until times and a plan; an
  end before the start runs past midnight, the same start and end means all
  day). They lose to Force and Pause and outrank the rules grid, in the order
  battery-low, program rules, schedule. Enabled with no plan set, a rule does
  nothing.
- Notify on switch shows a tray notification (plan and reason) for the app's
  own switches. Off by default.
- The hotkey cycles to the next plan and pins it, like tray Force, until you
  return to automatic. Off by default; the chord is editable in Settings
  (default Ctrl+Alt+P; letters, digits, F1–F24). An invalid chord is rejected
  with an explanation in the status card and the previous chord stays in
  effect.
- Recent Changes history (last 20 switches) persists in `history.json` next
  to the settings file and survives restarts.
- While Energy Saver is on, or a power plan is enforced by Group Policy, the
  status card says automatic switching is paused; sensing continues and a
  forced plan still applies.
- Force disables the rules grid until you press Return to automatic.
- The tray menu has Settings..., Show log, Automatic, Force plan, Power mode
  (Windows 11 slider submenu), Pause for 1 hour, Pause until restart, Resume,
  Keep awake for 1 hour, Keep awake until restart, Don't keep awake, Keep
  screen on, Open log folder, and Exit.

## Command line

The exe doubles as a scripting CLI (for shortcuts, AutoHotkey, Task
Scheduler, or batch files). Run it with one command; it prints a line of
text (JSON for `--list` and `--status`) and exits.

```powershell
PowerPlanSwitcher.exe --list
PowerPlanSwitcher.exe --set 381b4222-f694-41f0-9685-ff5bb260df2e
PowerPlanSwitcher.exe --set "High performance"
PowerPlanSwitcher.exe --cycle
PowerPlanSwitcher.exe --pause 30        # minutes; bare --pause is until restart
PowerPlanSwitcher.exe --resume
PowerPlanSwitcher.exe --status
PowerPlanSwitcher.exe --power-mode performance
PowerPlanSwitcher.exe --show
PowerPlanSwitcher.exe --help
```

- When the tray app is running, commands act on it (pause/cycle/status/show
  need the running instance; `--set` and `--power-mode` pin like the tray).
- When it is not running, `--list`, `--set`, and `--power-mode` talk to
  Windows directly and exit; the others report that the app is not running.
- Exit codes: `0` success, `1` command failed (e.g. unknown plan), `2`
  usage error or app not running for an instance-only command. `--verb=value`
  also works (`--pause=30`).

## Configuration

Settings live in `%LocalAppData%\PowerPlanSwitcher\settings.json`. Writes go
through a temp file and `File.Replace`, so a crash does not leave a half-written
file.

```json
{
  "version": 1,
  "rules": {
    "acActive": "381b4222-f694-41f0-9685-ff5bb260df2e",
    "batteryActive": "a1841308-3541-4fab-bc81-f71556f20b4a",
    "acIdle": "a1841308-3541-4fab-bc81-f71556f20b4a",
    "batteryIdle": "a1841308-3541-4fab-bc81-f71556f20b4a"
  },
  "idle": { "inputTimeoutMinutes": 5, "onScreensaver": true, "onLock": true },
  "battery": { "enabled": false, "lowPercent": 30, "plan": null },
  "schedule": { "enabled": false, "startMinutes": 1320, "endMinutes": 360, "plan": null },
  "hotkeyModifiers": 3,
  "hotkeyVirtualKey": 80,
  "processRules": [
    { "enabled": false, "mode": "Running", "processName": "", "plan": null }
  ],
  "notificationsEnabled": false,
  "hotkeyEnabled": false,
  "scanIntervalSeconds": 2,
  "startWithWindows": false,
  "checkForUpdates": true
}
```

The app also accepts the nested shape (`rules.active.ac`, `rules.idle.battery`).
Nested values win when a file contains both shapes. A bad GUID marks that cell
unset and reports it. A rule cell with a number where a GUID belongs is unset
too. A wrong JSON type on a scalar field resets that field to its default and
reports the field; the rest of the file is kept. Fields the app does not know
survive a save at the top level and in the `rules`, `idle`, `battery`, and
`processRules` items. Idle time clamps to 1 to 120 minutes, the scan
interval to 1 to 60 seconds, and the battery threshold to 5 to 95 percent.
`checkForUpdates` turns the daily GitHub check on or off. The last check time
lives in `update.json` next to the settings file.

The log is one file per day at
`%LocalAppData%\PowerPlanSwitcher\logs\app-YYYY-MM-DD.log`. The app keeps 14
days. A day's file rolls at 5 MB and keeps one `.1` part. The old `app.log` is no
longer written.

## Manual checklist

These tests need Windows 10 or 11 with both AC and battery available.

1. Leave the PC idle past the timeout. The plan changes to Power saver.
2. Move the mouse. It changes back within the scan interval.
3. Start the screensaver. The change is immediate.
4. Press Win+L, then unlock. The plan changes in both directions.
5. Unplug and replug the charger. The plan follows the battery and AC cells.
6. Pick a plan from Force, including a custom plan, then press Return to
   automatic. The grid is disabled while the plan is forced.
7. Pause for 1 hour, then change the plan in Windows Settings. The app leaves it
   alone until you press Resume.
8. Delete a plan the app points at. The cell shows Missing plan and the status
   card shows the warning. Pick another plan or Not set.
9. Toggle Start with Windows. Check the Run key under HKCU.
10. Launch the app twice. One tray icon appears and the first copy shows its
    settings window.
11. Corrupt `settings.json`. The app starts with defaults and writes
    `settings.json.bad`.
12. Put a string in `scanIntervalSeconds`. The other settings load, the interval
    uses its default, and the status card reports the field.
13. Open the log pane. It lists the daily files. Press Refresh after midnight to
    see the new day. Live updates the selected file.
14. Copy diagnostics and paste it into a text file. It includes the version and
    the last 40 log lines.
15. On a desktop with no battery, the On battery column is hidden.
16. Launch with the latest release already published (or temporarily point the
    check at a repo with a newer tag). The tray menu shows Update to X and the
    settings card offers Install update. Click it: the app downloads, swaps,
    and restarts on the new version.
17. Turn Check for updates off, restart, and watch the log: no update check
    line appears. Turn it back on and the next start checks again.
18. Enable the low-battery rule at 30% with Power saver. Drain (or simulate)
    below 30% on battery: the plan switches with reason "battery N%". Charge
    back above 35% (or plug in): the normal rule applies again. While
    charging, the rule does not trip.
19. Enable the process rule with a running program's name (for example
    notepad). The plan switches with reason "notepad running"; close the
    program and the normal rule applies again. Set Match to Foreground and
    the plan only applies while the program's window is active ("notepad in
    foreground"). Adding further rules under `processRules` in settings.json
    applies them in list order: the first match wins.
20. Turn Energy Saver on in Windows Settings. Automatic switching stops, the
    status card says so, and no error is shown. Force a plan from the tray:
    it still applies. Turn Energy Saver off: automatic switching resumes.
21. Change the plan yourself in Windows Settings (or with `powercfg
    /setactive`). Recent Changes gains an "external change" entry.
22. Point a cell at High performance, delete that plan, then use Create
    missing plan: a confirmation appears, the plan is recreated, and every
    rule that referenced it follows. Cancel the confirmation: nothing is
    created.
23. From the tray, choose Keep awake for 1 hour. The PC does not sleep; after
    the hour (or when you choose Don't keep awake) normal sleep returns.
    Check Keep screen on: the display stays on while awake is active.
24. Enable the hotkey, press Ctrl+Alt+P: the next plan is pinned (Forced in
    the status card, reason "hotkey" in Recent Changes). Press Return to
    automatic. Change the chord to Ctrl+Alt+Shift+F5: the old chord stops
    working and the new one cycles. Type an invalid chord (for example
    "banana"): the status card explains why and the previous chord keeps
    working. Disable the hotkey: the chord no longer cycles.
25. Enable Notify on switch, force a plan change: a tray notification shows
    the plan and its reason once. Disable it: switches queue silently.
26. Enable the schedule for the next few minutes with any plan. Within the
    scan interval the plan switches with reason "schedule HH:MM–HH:MM".
    Quick-edit `schedule` in settings.json to a window that already ended:
    the normal rule applies again.
27. Make a switch, then exit and relaunch the app. Recent Changes still
    shows the switch from before the restart.

## Uninstall

1. Exit from the tray menu.
2. Delete the `PowerPlanSwitcher` value under
   `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` if it is present.
3. Delete `%LocalAppData%\PowerPlanSwitcher`.

## Privacy

The app has no telemetry and no account. Its only network contact is a daily
check for a newer release on GitHub, plus the download when you choose to
update. Turn it off under General. Settings and logs stay under
`%LocalAppData%\PowerPlanSwitcher`.

## Known limitations

- Localisation: the UI is English-only. Strings sit inline in XAML and the
  view-model; moving them into resources, and following the Windows display
  language, is future work.
- Releases are unsigned (see Download), so the in-app updater relies on the
  SHA-256 checksum, plus signature verification when a signature is present.

## License

GPL-3.0, see [LICENSE](LICENSE). Fork of PowerPlanManager.
