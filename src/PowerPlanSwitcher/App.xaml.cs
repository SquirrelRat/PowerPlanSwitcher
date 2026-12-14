using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;
using PowerPlanSwitcher.Settings;
using MessageBox = System.Windows.MessageBox;

namespace PowerPlanSwitcher;

public partial class App : System.Windows.Application
{
    private const string SingleInstanceName = @"Local\PowerPlanSwitcher-SingleInstance";
    private const string ShowWindowEventName = @"Local\PowerPlanSwitcher-ShowWindow";

    private static Mutex? _mutex;
    private static bool _ownsMutex;
    private EventWaitHandle? _showEvent;
    private volatile bool _shuttingDown;

    private SystemProbe? _probe;
    private AppState? _state;
    private PlanMonitor? _monitor;
    private TrayIconManager? _tray;
    private SettingsWindow? _settings;
    private ConfigStore? _configStore;
    private UpdateService? _updateService;
    private System.Windows.Threading.DispatcherTimer? _updateTimer;
    private string? _restartPath;
    private Thread? _showWindowThread;
    private CliPipeServer? _cliServer;
    private Window? _hotkeyHost;
    private HwndSource? _hotkeySource;
    private bool _hotkeyRegistered;

    private const int HotkeyId = 1;
    private const int WmHotkey = 0x0312;
    private const uint ModNoRepeat = 0x4000;

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            AppLog.Configure(AppPaths.LogDirectory);
        }
        catch (Exception)
        {
        }

        // Register before the single-instance check so the second instance
        // also logs instead of crashing silently on exit.
        DispatcherUnhandledException += (_, args) =>
        {
            try
            {
                AppLog.Error("unhandled UI exception: " + args.Exception);
            }
            catch (Exception)
            {
            }

            // Only swallow the exception once the app is fully up (tray and
            // monitor exist), and try to put the settings window back in front
            // of the user. Before that point a startup failure must stay fatal
            // instead of leaving a windowless zombie process behind.
            bool appIsUp = _tray is not null && _monitor is not null && _state is not null;
            args.Handled = appIsUp;

            if (appIsUp)
            {
                try
                {
                    ShowSettings();
                }
                catch (Exception)
                {
                }
            }
        };
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            try
            {
                AppLog.Error("unhandled background exception: " + args.ExceptionObject);
            }
            catch (Exception)
            {
            }
        };

        // CLI mode: a second process carrying a command. Handle it (via the
        // running instance's pipe, or directly) and exit before any window,
        // tray icon or single-instance machinery exists.
        if (e.Args.Length > 0)
        {
            int exitCode = RunCli(e.Args);
            Environment.ExitCode = exitCode;
            Shutdown();
            return;
        }

        // The show-window event must exist before anything else: a second
        // instance signals it, and creating it late loses fast double-launches.
        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowWindowEventName);
        }
        catch (Exception)
        {
            // Second-instance signal degrades to "just exit"; the app still runs.
            _showEvent = null;
        }

        _mutex = AcquireSingleInstance(out bool created);
        _ownsMutex = created;

        if (!created)
        {
            // Another copy is running. Ask it to show itself and go away.
            SignalShowWindow();
            Shutdown();
            return;
        }

        try
        {
            InitializeApp();
        }
        catch (Exception ex)
        {
            AppLog.Error("startup failed: " + ex);

            try
            {
                MessageBox.Show(
                    "Power Plan Switcher could not start.\n\n" +
                    "The details were written to:\n" + AppPaths.LogDirectory,
                    "Power Plan Switcher",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            catch (Exception)
            {
            }

            Shutdown();
        }
    }

    private void InitializeApp()
    {
        AppLog.Info("starting");

        _configStore = new ConfigStore(AppPaths.DataDirectory);

        bool firstRun = false;
        try
        {
            firstRun = !File.Exists(_configStore.SettingsPath);
        }
        catch (Exception)
        {
        }

        string? configProblem = null;
        _configStore.ProblemReported += message =>
        {
            if (_state is null)
            {
                configProblem = configProblem is null
                    ? message
                    : configProblem + " " + message;
                return;
            }

            // A save failure after startup must reach the window, not just the log.
            _state.LastProblem = message;
            _state.LastProblemKind = ProblemKind.SettingsWriteFailed;
            _state.NotifyChanged();
        };

        var config = _configStore.Load();
        if (config.Rules.UnsetSlots.Count > 0)
        {
            AppLog.Info($"rules with unset cells: {string.Join(", ", config.Rules.UnsetSlots)}");
        }

        var planService = new PowerPlanService();
        var plans = planService.ListPlans() ?? Array.Empty<PowerPlanInfo>();
        var active = planService.GetActivePlan();

        _probe = new SystemProbe();

        _state = new AppState
        {
            Config = config,
            Plans = plans,
            ActivePlan = active,
            HasBattery = _probe.HasBattery(),
            // Config-load problems are sticky: LastProblemKind is ConfigLoad so
            // routine switch passes never clear them.
            LastProblem = configProblem,
            LastProblemKind = configProblem is null ? null : ProblemKind.ConfigLoad,
        };

        // Recent Changes survives restarts: restore it, then save on change.
        var historyStore = new HistoryStore(AppPaths.DataDirectory);
        _state.RestoreHistory(historyStore.Load());
        _state.HistoryChanged += () => historyStore.Save(_state.History);

        _monitor = new PlanMonitor(_probe, _state, planService);

        // Apply the rules immediately, then watch for lock and unlock.
        _monitor.RunNow();
        _probe.WatchLock(_ =>
        {
            Dispatcher.Invoke(() => _monitor?.RunNow(), DispatcherPriority.Background);
        });

        // React to plug/unplug at once instead of waiting for the next poll
        // (which can be up to the user-set 60s scan interval away).
        _probe.WatchPowerMode(() =>
        {
            Dispatcher.Invoke(() => _monitor?.RunNow(), DispatcherPriority.Background);
        });

        _tray = new TrayIconManager(_state);
        _tray.OpenSettingsRequested += () => Dispatcher.Invoke(() => ShowSettings());
        _tray.OpenLogRequested += () => Dispatcher.Invoke(() => ShowSettings(showLog: true));
        _tray.ForcePlanRequested += plan => Dispatcher.Invoke(() => SetForcedPlan(plan));
        _tray.PowerModeRequested += mode => Dispatcher.Invoke(() => SetPowerMode(mode));
        _tray.PauseRequested += duration => Dispatcher.Invoke(() => PauseSwitching(duration));
        _tray.ResumeRequested += () => Dispatcher.Invoke(ResumeSwitching);
        _tray.AwakeRequested += (mode, duration, keepScreen) => Dispatcher.Invoke(() =>
        {
            if (_state is null)
            {
                return;
            }

            switch (mode)
            {
                case AwakeMode.Timed when duration is { } span:
                    _state.SetAwake(AwakeMode.Timed, DateTimeOffset.Now + span, keepScreen);
                    AppLog.Info($"keep-awake for {span.TotalMinutes:0} min");
                    break;
                case AwakeMode.Indefinite:
                    _state.SetAwake(AwakeMode.Indefinite, null, keepScreen);
                    AppLog.Info("keep-awake until restart");
                    break;
                default:
                    _state.ClearAwake();
                    if (keepScreen != _state.KeepScreenOn)
                    {
                        _state.SetAwake(AwakeMode.Off, null, keepScreen);
                    }

                    AppLog.Info("keep-awake off");
                    break;
            }

            _state.NotifyChanged();
            _monitor?.RunNow();
        });
        _tray.UpdateRequested += () => Dispatcher.Invoke(InstallUpdate);
        _tray.CheckUpdateRequested += () => Dispatcher.Invoke(() => _ = RunUpdateCheckAsync(force: true));
        _tray.ExitRequested += () => Dispatcher.Invoke(ExitApp);

        InitializeHotkey();

        // Remove the leftover exe from a previous self-update, then start
        // checking; the hourly timer defers to the 24-hour gate inside.
        UpdateService.TryDeleteOldExe();
        _updateService = new UpdateService(_state, AppPaths.DataDirectory);
        _updateTimer = new System.Windows.Threading.DispatcherTimer(
            TimeSpan.FromHours(1),
            System.Windows.Threading.DispatcherPriority.Background,
            (_, _) => _ = RunUpdateCheckAsync(),
            Dispatcher);
        _updateTimer.Start();

        StartShowWindowListener();

        // CLI channel for second processes (--pause, --status, …).
        _cliServer = new CliPipeServer(HandleCliRequest);
        _cliServer.Start();

        var autoStart = new AutoStart();
        if (config.StartWithWindows)
        {
            // Heal a stale path (exe moved) by comparing values, not just presence.
            if (AutoStart.CanRegister &&
                !string.Equals(autoStart.RegisteredCommand(), AutoStart.StartupCommand, StringComparison.Ordinal))
            {
                autoStart.SetEnabled(true);
            }
        }
        else if (autoStart.IsEnabled())
        {
            autoStart.SetEnabled(false);
        }

        if (firstRun)
        {
            _tray.ShowWelcome();
        }

        AppLog.Info("ready");

        _ = RunUpdateCheckAsync();
    }

    private const uint AttachParentProcess = 0xFFFFFFFF;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(uint dwProcessId);

    /// <summary>
    /// This is a GUI-subsystem (WinExe) process: launched from cmd or
    /// PowerShell it has no console, so Console writes would vanish.
    /// Attach to the parent console and reopen the writers when it succeeds.
    /// Redirected output (pipes, files) already has valid handles and is kept.
    /// </summary>
    private static void EnsureConsole()
    {
        try
        {
            if (!AttachConsole(AttachParentProcess))
            {
                return;
            }

            var stdout = Console.OpenStandardOutput();
            if (stdout != Stream.Null)
            {
                Console.SetOut(new StreamWriter(stdout) { AutoFlush = true });
            }

            var stderr = Console.OpenStandardError();
            if (stderr != Stream.Null)
            {
                Console.SetError(new StreamWriter(stderr) { AutoFlush = true });
            }
        }
        catch (Exception)
        {
            // No console: output is lost, the exit code still works.
        }
    }

    /// <summary>Runs one CLI invocation in this short-lived process; returns the exit code.</summary>
    private static int RunCli(string[] args)
    {
        EnsureConsole();

        if (!CliParser.TryParse(args, out CliRequest? request, out string? error))
        {
            Console.Error.WriteLine(error);
            Console.Error.WriteLine();
            Console.Error.WriteLine(CliParser.Usage);
            return 2;
        }

        if (request!.Verb == CliVerb.Help)
        {
            Console.WriteLine(CliParser.Usage);
            return 0;
        }

        return CliRunner.Run(request);
    }

    /// <summary>Pipe entry point (pipe thread): parse, then execute on the UI thread.</summary>
    private string HandleCliRequest(string line)
    {
        try
        {
            if (!CliParser.TryParseLine(line, out CliRequest? request, out string? error))
            {
                return "error: " + error;
            }

            return Dispatcher.Invoke(() => ExecuteCliRequest(request!));
        }
        catch (Exception ex)
        {
            AppLog.Error("CLI request failed: " + ex);
            return "error: " + ex.Message;
        }
    }

    private string ExecuteCliRequest(CliRequest request)
    {
        if (_state is null || _monitor is null)
        {
            return "error: the app is still starting; try again in a moment.";
        }

        switch (request.Verb)
        {
            case CliVerb.List:
                RefreshForCli();
                return CliRunner.FormatPlanListJson(_state.Plans, _state.ActivePlan?.Guid);

            case CliVerb.Set:
            {
                RefreshForCli();
                var (plan, error) = CliRunner.ResolvePlan(_state.Plans, request.Argument ?? "");
                if (error is not null || plan is null)
                {
                    return "error: " + error;
                }

                SetForcedPlan(plan.Guid, "cli");
                return _state.ActivePlan?.Guid == plan.Guid
                    ? $"Active plan is now {plan.Name} ({plan.Guid})"
                    : $"error: could not activate plan '{plan.Name}'.";
            }

            case CliVerb.Cycle:
            {
                RefreshForCli();
                Guid? next = CyclePlan("cli");
                if (next is null)
                {
                    return "error: no power plans to cycle through.";
                }

                var plan = _state.FindPlan(next);
                return _state.ActivePlan?.Guid == next
                    ? $"Active plan is now {plan?.Name ?? next.Value.ToString()} ({next})"
                    : $"error: could not activate the next plan.";
            }

            case CliVerb.Pause:
                PauseSwitching(request.PauseMinutes is { } minutes
                    ? TimeSpan.FromMinutes(minutes)
                    : null);
                return request.PauseMinutes is { } m
                    ? $"Paused automatic switching for {m} minute{(m == 1 ? "" : "s")}"
                    : "Paused automatic switching until resumed or the app restarts";

            case CliVerb.Resume:
                ResumeSwitching();
                return "Resumed automatic switching";

            case CliVerb.Status:
                RefreshForCli();
                return BuildStatusJson();

            case CliVerb.PowerMode:
            {
                bool onAc = (_state.Target?.PowerSource ?? PowerSource.Ac) != PowerSource.Battery;
                bool ok = SetPowerMode(request.Mode!.Value);
                return ok
                    ? $"Power mode set to {PowerModes.DisplayName(request.Mode.Value)} ({(onAc ? "AC" : "DC")})"
                    : "error: power modes are only available on Windows 11, or setting the mode failed.";
            }

            case CliVerb.Show:
                ShowSettings();
                return "Showing settings";

            default:
                return "error: unknown command.";
        }
    }

    /// <summary>Fresh state for CLI answers: re-read plans/policy, run one pass.</summary>
    private void RefreshForCli()
    {
        _monitor?.InvalidateCaches();
        _monitor?.RunNow();
    }

    private string BuildStatusJson()
    {
        bool onAc = (_state!.Target?.PowerSource ?? PowerSource.Ac) != PowerSource.Battery;
        PowerMode? powerMode = PowerModeApi.IsAvailable ? PowerModeApi.GetCurrentMode(onAc) : null;

        var status = new Dictionary<string, object?>
        {
            ["version"] = AppInfo.Version,
            ["selfContained"] = DeploymentInfo.IsSelfContained(),
            ["mode"] = _state.Paused ? "paused" : _state.ForcedPlan is not null ? "forced" : "automatic",
            ["paused"] = _state.Paused,
            ["pausedUntil"] = _state.PausedUntil?.ToString("o"),
            ["forcedPlanGuid"] = _state.ForcedPlan?.ToString(),
            ["activePlan"] = _state.ActivePlan is null
                ? null
                : new Dictionary<string, object?>
                {
                    ["name"] = _state.ActivePlan.Name,
                    ["guid"] = _state.ActivePlan.Guid.ToString(),
                },
            ["targetPlanGuid"] = _state.Target?.PlanGuid?.ToString(),
            ["targetReason"] = _state.Target?.Reason,
            ["targetForced"] = _state.Target?.Forced,
            ["activity"] = _state.Target?.Activity.ToString().ToLowerInvariant(),
            ["powerSource"] = _state.Target?.PowerSource.ToString().ToLowerInvariant(),
            ["energySaverDeferred"] = _state.EnergySaverDeferred,
            ["policyEnforced"] = _state.PolicyEnforced,
            ["powerModeAvailable"] = PowerModeApi.IsAvailable,
            ["powerMode"] = powerMode is { } mode ? PowerModes.DisplayName(mode) : null,
            ["powerModeSource"] = onAc ? "AC" : "DC",
            ["lastProblem"] = _state.LastProblem,
            ["pendingUpdateVersion"] = _state.PendingUpdate?.Version,
            ["lastChecked"] = _state.LastChecked.ToString("o"),
        };

        return JsonSerializer.Serialize(status);
    }

    private async Task RunUpdateCheckAsync(bool force = false)
    {
        if (_updateService is null)
        {
            return;
        }

        try
        {
            await _updateService.CheckAsync(force);
        }
        catch (Exception ex)
        {
            AppLog.Error("update check failed: " + ex);
        }
    }

    private async void InstallUpdate()
    {
        if (_updateService is null)
        {
            return;
        }

        try
        {
            if (await _updateService.ApplyAsync())
            {
                // Start the new exe only after this instance releases the
                // single-instance mutex, or the new one exits at once.
                _restartPath = _updateService.RestartPath;
                ExitApp();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("installing update failed: " + ex);
        }
    }

    private void ShowSettings(bool showLog = false)
    {
        try
        {
            if (_state is null || _monitor is null)
            {
                return;
            }

            if (_settings is null)
            {
                _settings = new SettingsWindow(_state, _monitor, SaveConfig, InstallUpdate,
                    () => _ = RunUpdateCheckAsync(force: true));
            }

            _settings.Refresh();

            if (showLog)
            {
                _settings.ShowLog();
            }

            if (_settings.WindowState == WindowState.Minimized)
            {
                _settings.WindowState = WindowState.Normal;
            }

            if (!_settings.IsVisible)
            {
                _settings.Show();
            }

            _settings.Activate();
        }
        catch (Exception ex)
        {
            AppLog.Error("showing settings failed: " + ex);

            // The window may exist even though showing it failed. Close it for
            // real so its timer and subscriptions are released; otherwise they
            // leak while the next ShowSettings builds a second window.
            try
            {
                _settings?.ForceClose();
            }
            catch (Exception)
            {
            }

            _settings = null;
        }
    }

    private void SaveConfig()
    {
        if (_state is null)
        {
            return;
        }

        SyncHotkeyRegistration();

        try
        {
            bool saved = _configStore?.Save(_state.Config) ?? false;

            if (saved && _state.LastProblemKind is ProblemKind.ConfigLoad or ProblemKind.SettingsWriteFailed)
            {
                _state.LastProblem = null;
                _state.LastProblemKind = null;
                _state.NotifyChanged();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("saving settings failed: " + ex);
        }
    }

    /// <summary>Null puts the app back on automatic.</summary>
    private void SetForcedPlan(Guid? plan, string? reason = null)
    {
        if (_state is null || _monitor is null)
        {
            return;
        }

        try
        {
            if (plan is not null && _state.FindPlan(plan) is null)
            {
                AppLog.Warn("cannot force a plan that is not on this PC: " + plan);
                return;
            }

            _state.Resume();
            _state.ForcedPlan = plan;
            _state.ForcedReason = plan is null ? null : reason;

            AppLog.Info(plan is null
                ? "automatic mode restored"
                : "forced plan: " + plan);

            _monitor.RunNow();
        }
        catch (Exception ex)
        {
            AppLog.Error("forcing a plan failed: " + ex);
        }
    }

    /// <summary>Sets the Windows 11 power mode (overlay) for the current power source. True on success.</summary>
    private bool SetPowerMode(PowerMode mode)
    {
        try
        {
            bool onAc = (_state?.Target?.PowerSource ?? PowerSource.Ac) != PowerSource.Battery;
            bool ok = PowerModeApi.TrySetCurrentMode(mode, onAc);
            AppLog.Info(ok
                ? $"power mode set to {PowerModes.DisplayName(mode)} ({(onAc ? "AC" : "DC")})"
                : "setting power mode failed (power mode APIs unavailable on this Windows version)");

            _state?.NotifyChanged();
            return ok;
        }
        catch (Exception ex)
        {
            AppLog.Error("setting power mode failed: " + ex);
            return false;
        }
    }

    private void PauseSwitching(TimeSpan? duration)
    {
        if (_state is null)
        {
            return;
        }

        _state.Pause(duration);

        AppLog.Info(duration is null
            ? "switching paused until restart"
            : $"switching paused for {duration.Value.TotalMinutes:0} min");

        _state.NotifyChanged();
    }

    private void ResumeSwitching()
    {
        if (_state is null)
        {
            return;
        }

        _state.Resume();
        AppLog.Info("switching resumed");
        _monitor?.RunNow();
    }

    /// <summary>Creates the never-shown window that owns the Ctrl+Alt+P hotkey.</summary>
    private void InitializeHotkey()
    {
        try
        {
            _hotkeyHost = new Window
            {
                WindowStyle = WindowStyle.None,
                ShowInTaskbar = false,
                Visibility = Visibility.Hidden,
                Width = 1,
                Height = 1,
                Left = -10000,
                Top = -10000,
            };
            IntPtr hwnd = new WindowInteropHelper(_hotkeyHost).EnsureHandle();
            _hotkeySource = HwndSource.FromHwnd(hwnd);
            _hotkeySource?.AddHook(HotkeyHook);
            SyncHotkeyRegistration();
        }
        catch (Exception ex)
        {
            AppLog.Error("hotkey init failed: " + ex);
        }
    }

    private IntPtr HotkeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            try
            {
                CyclePlanViaHotkey();
            }
            catch (Exception ex)
            {
                AppLog.Error("hotkey cycle failed: " + ex);
            }

            handled = true;
        }

        return IntPtr.Zero;
    }

    private void CyclePlanViaHotkey() => CyclePlan("hotkey");

    /// <summary>Pins the plan after the active one; returns its GUID, or null when there are no plans.</summary>
    private Guid? CyclePlan(string reason)
    {
        if (_state is null || _state.Plans.Count == 0)
        {
            return null;
        }

        int index = -1;
        if (_state.ActivePlan is not null)
        {
            for (int i = 0; i < _state.Plans.Count; i++)
            {
                if (_state.Plans[i].Guid == _state.ActivePlan.Guid)
                {
                    index = i;
                    break;
                }
            }
        }

        Guid next = _state.Plans[(index + 1) % _state.Plans.Count].Guid;
        SetForcedPlan(next, reason);
        return next;
    }

    private HotkeyChord? _registeredChord;

    private void SyncHotkeyRegistration()
    {
        if (_hotkeyHost is null || _state is null)
        {
            return;
        }

        try
        {
            IntPtr hwnd = new WindowInteropHelper(_hotkeyHost).Handle;
            bool want = _state.Config.HotkeyEnabled;
            HotkeyChord chord = _state.Config.HotkeyChord;

            // Chord changed while registered: drop the old binding first.
            if (_hotkeyRegistered && _registeredChord is not null && _registeredChord != chord)
            {
                UnregisterHotKey(hwnd, HotkeyId);
                _hotkeyRegistered = false;
                _registeredChord = null;
            }

            if (want && !_hotkeyRegistered)
            {
                bool ok = RegisterHotKey(hwnd, HotkeyId, chord.Modifiers | ModNoRepeat, chord.VirtualKey);
                _hotkeyRegistered = ok;
                _registeredChord = ok ? chord : null;
                if (!ok)
                {
                    _state.LastProblem = $"{chord} is already in use by another app, so the hotkey was not registered.";
                    _state.LastProblemKind = ProblemKind.TransientCheck;
                    _state.NotifyChanged();
                    AppLog.Warn("hotkey registration failed (chord in use): " + chord);
                }
            }
            else if (!want && _hotkeyRegistered)
            {
                UnregisterHotKey(hwnd, HotkeyId);
                _hotkeyRegistered = false;
                _registeredChord = null;
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("hotkey sync failed: " + ex);
        }
    }

    private void CleanupHotkey()
    {
        try
        {
            if (_hotkeyRegistered && _hotkeyHost is not null)
            {
                UnregisterHotKey(new WindowInteropHelper(_hotkeyHost).Handle, HotkeyId);
                _hotkeyRegistered = false;
            }

            _hotkeySource?.RemoveHook(HotkeyHook);
            _hotkeySource = null;
        }
        catch (Exception)
        {
        }
    }

    private void ExitApp()
    {
        CleanupHotkey();
        try
        {
            if (_state is not null)
            {
                _configStore?.Save(_state.Config);
            }
        }
        catch (Exception)
        {
        }

        try
        {
            AppLog.Info("exiting");
        }
        catch (Exception)
        {
        }

        try
        {
            _tray?.Dispose();
        }
        catch (Exception)
        {
        }

        _tray = null;

        try
        {
            _cliServer?.Dispose();
        }
        catch (Exception)
        {
        }

        _cliServer = null;

        // OnExit releases the mutex after the dispatcher stops. Releasing here
        // would let a fast relaunch exit while this process is still tearing down.
        Shutdown();
    }

    /// <summary>
    /// Takes the single-instance mutex. Creating a mutex does not raise
    /// AbandonedMutexException; a dead owner's object is simply gone.
    /// </summary>
    private static Mutex AcquireSingleInstance(out bool created)
    {
        created = false;

        try
        {
            return new Mutex(initiallyOwned: true, SingleInstanceName, out created);
        }
        catch (Exception)
        {
            // Mutex creation failed (e.g. security). Fall back to an existing
            // handle so this instance exits as the "second" one.
            try
            {
                created = false;
                return Mutex.OpenExisting(SingleInstanceName);
            }
            catch (Exception)
            {
                // Nobody owns it (or creation failed twice): propagate the real
                // createdNew so this instance does not mistake itself for a
                // phantom second copy and exit.
                var fallback = new Mutex(initiallyOwned: false, SingleInstanceName, out bool fallbackCreated);
                created = fallbackCreated;
                if (created)
                {
                    try
                    {
                        // Another instance can take ownership between creation
                        // and the wait; only a successful wait means we own it.
                        created = fallback.WaitOne(TimeSpan.Zero);
                    }
                    catch (Exception)
                    {
                        created = false;
                    }
                }

                return fallback;
            }
        }
    }

    private static void SignalShowWindow()
    {
        try
        {
            using var existing = EventWaitHandle.OpenExisting(ShowWindowEventName);
            existing.Set();
        }
        catch (Exception)
        {
            // The first instance may just be starting. Nothing else to do.
        }
    }

    private void StartShowWindowListener()
    {
        if (_showEvent is null)
        {
            return;
        }

        _showWindowThread = new Thread(() =>
        {
            try
            {
                while (!_shuttingDown)
                {
                    _showEvent.WaitOne();

                    if (_shuttingDown)
                    {
                        break;
                    }

                    Dispatcher.Invoke(() => ShowSettings());
                }
            }
            catch (Exception ex)
            {
                if (!_shuttingDown)
                {
                    AppLog.Error("show-window listener stopped: " + ex);
                }
            }
        })
        {
            IsBackground = true,
            Name = "ShowWindowListener",
        };

        _showWindowThread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _shuttingDown = true;

        try
        {
            _showEvent?.Set();
        }
        catch (Exception)
        {
        }

        try
        {
            _showWindowThread?.Join(1000);
        }
        catch (Exception)
        {
        }

        try
        {
            _probe?.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _monitor?.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _tray?.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _cliServer?.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _showEvent?.Dispose();
        }
        catch (Exception)
        {
        }

        ReleaseMutexIfOwned();

        try
        {
            if (_restartPath is not null)
            {
                System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(_restartPath) { UseShellExecute = true });
            }
        }
        catch (Exception)
        {
            // The user can still start the updated exe by hand.
        }

        base.OnExit(e);
    }

    private static void ReleaseMutexIfOwned()
    {
        if (!_ownsMutex)
        {
            try
            {
                _mutex?.Dispose();
            }
            catch (Exception)
            {
            }

            _mutex = null;
            return;
        }

        try
        {
            _mutex?.ReleaseMutex();
        }
        catch (Exception)
        {
            // Already released, abandoned, or not owned anymore.
        }

        try
        {
            _mutex?.Dispose();
        }
        catch (Exception)
        {
        }

        _mutex = null;
        _ownsMutex = false;
    }
}
