# Changelog

## 0.5.0

- Program rules can now be a list: several rules in priority order, each
  matching a program while it runs or only while it is in the foreground.
  The settings window edits the first rule, has a mode selector and a picker
  of running programs; further rules live under `processRules` in
  `settings.json`. The old single `processRule` setting migrates on load.
- New schedule window under Context: a plan between a start and end time,
  optionally wrapping past midnight. It ranks below the battery and program
  rules and above the four-cell matrix.
- Windows 11 Power mode submenu in the tray (Best efficiency / Balanced /
  Best performance) for the current power source, with the active mode
  checked. Disabled on Windows 10, where those APIs do not exist.
- Command line: `--list`, `--set`, `--cycle`, `--pause [minutes]`,
  `--resume`, `--status`, `--power-mode`, `--show` and `--help`. Commands act
  on the running tray app over a local pipe; without it, `--list`, `--set`
  and `--power-mode` use the Windows APIs directly. Exit codes 0/1/2.
- The hotkey chord is rebindable (default Ctrl+Alt+P; letters, digits,
  F1-F24). An invalid chord is explained in the status card and the old one
  keeps working.
- Recent Changes history persists across restarts in `history.json`.
- Updates: the download streams to disk with an incremental checksum, each
  request has its own generous timeout instead of one 15-second cap, and a
  failed check no longer postpones the next automatic check by a day.
  A downloaded update with an invalid Authenticode signature is refused;
  unsigned builds still install on their checksum, with a logged warning.
- Releases now also publish a self-contained exe that needs no .NET
  runtime, plus winget manifests under `packaging/winget/`.
- Lighter background loop: one power-status read per pass instead of five,
  the plan list and policy check are cached, and plugging or unplugging
  reacts immediately instead of waiting for the next scan.
- The tray icon comes back after Explorer restarts.
- Settings window: a sidebar with pages (Status, Rules, Context, General,
  Recent changes, Log) replaces the single long scroll.
- Fixes: an unhandled UI exception no longer leaves a windowless process
  running once the app is up, the single-instance fallback no longer makes
  the app exit as a phantom second copy, and an unknown power source no
  longer blocks the battery and program rules whose own inputs are known.

## 0.4.1

- Manual update check: a Check now button under Settings > General (and a
  Check for updates tray item) checks GitHub immediately instead of waiting
  for the daily automatic check. The status line shows checking, up to date,
  or a failure; the button is disabled while a check runs.

## 0.4.0

- Recent Changes now shows why each switch happened (the trigger reason),
  including battery-low and process-rule switches.
- Plan changes the app did not make (OEM utilities, policy, other tools) are
  recorded as external changes instead of passing silently.
- While Windows Energy Saver is on, or a power plan is enforced by Group
  Policy, automatic switching defers and the status card says so. Sensing
  (battery, processes, plan reads) continues; a forced plan still applies.
- A referenced built-in plan that is missing on this PC (common on Modern
  Standby laptops) can be created from its template with one click, after a
  confirmation for High/Ultimate Performance. Every rule referencing that
  template is repointed at the new plan.
- Context rules under Settings > Context: a low-battery plan (threshold
  5-95%, releases 5 points higher, only while discharging) and a
  process-presence rule (one named program). Both are off by default and
  outrank the four-cell matrix; Force and Pause still win over them.
- Keep-awake from the tray: for 1 hour, until restart, or off, with an
  optional keep-screen-on. Session only; never persisted.
- Optional Ctrl+Alt+P hotkey cycles plans and pins the next one (like tray
  Force) until you return to automatic. Optional switch notifications
  (off by default) show the plan and its reason.

## 0.3.1

- Settings window polish: the window sits on a subtle gradient backdrop
  instead of flat color, the rules grid has an anchored header with a band
  behind it, the status line has an idle/active dot, the mode pill is tinted
  when forced or paused, the empty Recent Changes card hides itself, and the
  GENERAL rows share one layout.
- The tray menu header stays short (plan plus mode); the detail moved to the
  tooltip. Disabled tray text is brighter.

## 0.3.0

- The app checks GitHub once a day for a newer release, on startup and every
  24 hours while running. A toggle under General turns the check off; it is
  on by default.
- When a newer release is out, the tray menu and the settings status card
  offer Update. The download is checked against the published SHA-256 before
  anything is replaced, the exe is swapped, and the app restarts.
- If the exe sits somewhere the app cannot write, the release page opens
  instead. A failed check or download is shown in the status card and tried
  again the next day.
- The last check time lives in `update.json` next to the settings file; the
  settings file gains only `checkForUpdates`.

## 0.2.1

- The tray menu follows a light or dark switch made while the app runs, and
  uses system colors under high contrast.
- A settings window that fails mid-open is closed and cleaned up instead of
  lingering hidden beside a new one.
- The settings file name and the plan-change key each live in one place.
- The README documents the startup check on the Start with Windows entry and
  lists the full tray menu.

## 0.2.0

- A wrong-typed settings field now falls back to its default and is named in the
  problem message. The rest of the file still loads. A bad rule cell is unset
  and reported.
- Unknown fields in the root, rules, and idle sections are kept when the settings
  are saved.
- A settings file written by a newer schema loads with a warning.
- Save failures show in the status card. A startup failure shows an error message
  instead of leaving a hidden process.
- The status card shows problems, the current mode, the last check time, and the
  five most recent switches.
- Pause for 1 hour or until restart is available from the tray and the settings
  window.
- Force lists every plan on the PC, including custom plans. While a plan is
  forced, the rules grid is disabled and Return to automatic sits in the status
  card.
- A plan that is no longer installed shows as Missing plan. A failed power API
  call is reported as a read failure, not a deleted plan.
- An unknown power source leaves the active plan alone.
- Logs are one file per day under `logs`, kept for 14 days. Each day's file
  rolls at 5 MB and keeps one `.1` part. The settings window has a log pane with a
  date picker, live refresh, open file, open folder, and copy.
- Copy diagnostics writes the version, plan list, paths, and recent log lines to
  the clipboard.
- The window follows light, dark, and high contrast themes. ComboBox, TextBox,
  Button, CheckBox, ScrollBar, and the title bar are themed. The plan pickers,
  timeout field, checkboxes, and log controls have accessible names, the main
  buttons have access keys, and keyboard focus is visible. DPI is per-monitor.
- New installs start with Start with Windows off. Existing settings are
  unchanged.
- The app has an icon, a version line in settings, and a one-time tray hint on
  first run.
- Building needs SDK 9.0.200 or newer because the solution is `.slnx`. Release
  tags now set the file version.
- New tests cover config parsing, daily log files, app state, and the settings
  view model.

## 0.1.0

First public version.
