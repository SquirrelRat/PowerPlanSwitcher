using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Theme;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// The tray icon and its menu. Owns no decisions: it shows the state and
/// forwards user intent.
/// </summary>
public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Icon _idleIcon;
    private readonly Icon _activeIcon;
    private readonly Icon _boostIcon;
    private readonly Icon _pausedIcon;
    private readonly AppState _state;
    private readonly ContextMenuStrip _menu;
    private readonly ToolStripMenuItem _headerItem;
    private readonly ToolStripMenuItem _autoItem;
    private readonly ToolStripMenuItem _forceMenu;
    private readonly ToolStripMenuItem _powerModeMenu;
    private readonly ToolStripMenuItem _powerModeEfficiencyItem;
    private readonly ToolStripMenuItem _powerModeBalancedItem;
    private readonly ToolStripMenuItem _powerModePerformanceItem;
    private readonly ToolStripMenuItem _pauseHourItem;
    private readonly ToolStripMenuItem _pauseRestartItem;
    private readonly ToolStripMenuItem _resumeItem;
    private readonly ToolStripMenuItem _awakeHourItem;
    private readonly ToolStripMenuItem _awakeRestartItem;
    private readonly ToolStripMenuItem _keepScreenItem;
    private string? _lastBalloonedProblem;
    private string? _lastPlanKey;
    private string? _lastUpdateBalloon;
    private DateTimeOffset? _lastNotifiedSwitchAt;
    private string? _lastBalloonedUpdateStatus;
    private readonly ToolStripMenuItem _updateItem;
    private readonly SynchronizationContext? _uiContext;
    private readonly TaskbarCreatedWindow? _taskbarWindow;
    private bool? _darkMenu;

    private static readonly Color DarkMenuText = Color.FromArgb(0xF2, 0xF2, 0xF4);

    public TrayIconManager(AppState state)
    {
        _state = state;

        // History is restored before the tray exists; without this seed the
        // first refresh would balloon last session's switch all over again.
        _lastNotifiedSwitchAt = state.History.Count > 0 ? state.History[^1].At : null;

        _idleIcon = TrayIcons.Idle;
        _activeIcon = TrayIcons.Active;
        _boostIcon = TrayIcons.Boost;
        _pausedIcon = TrayIcons.Paused;

        _menu = new ContextMenuStrip();
        _uiContext = SynchronizationContext.Current;
        ApplyMenuTheme();

        _headerItem = new ToolStripMenuItem("Power Plan Switcher") { Enabled = false };
        _menu.Items.Add(_headerItem);
        _menu.Items.Add(new ToolStripSeparator());

        _updateItem = Item("Update...", () => UpdateRequested?.Invoke());
        _updateItem.Visible = false;
        _menu.Items.Add(_updateItem);
        _menu.Items.Add(Item("Check for updates", () => CheckUpdateRequested?.Invoke()));

        _menu.Items.Add(Item("Settings...", () => OpenSettingsRequested?.Invoke()));
        _menu.Items.Add(Item("Show log", () => OpenLogRequested?.Invoke()));
        _menu.Items.Add(new ToolStripSeparator());

        _autoItem = new ToolStripMenuItem("Automatic", null, (_, _) => ForcePlanRequested?.Invoke(null));
        _menu.Items.Add(_autoItem);

        _forceMenu = new ToolStripMenuItem("Force plan");
        _menu.Items.Add(_forceMenu);

        // Windows 11 Power Mode (overlay) submenu. Disabled with an explanatory
        // label where the APIs do not exist (Windows 10); see RefreshPowerModes.
        _powerModeMenu = new ToolStripMenuItem("Power mode");
        _powerModeEfficiencyItem = PowerModeItem(PowerMode.BestEfficiency);
        _powerModeBalancedItem = PowerModeItem(PowerMode.Balanced);
        _powerModePerformanceItem = PowerModeItem(PowerMode.BestPerformance);
        _powerModeMenu.DropDownItems.Add(_powerModeEfficiencyItem);
        _powerModeMenu.DropDownItems.Add(_powerModeBalancedItem);
        _powerModeMenu.DropDownItems.Add(_powerModePerformanceItem);
        _menu.Items.Add(_powerModeMenu);

        _menu.Items.Add(new ToolStripSeparator());

        _pauseHourItem = Item("Pause for 1 hour", () => PauseRequested?.Invoke(TimeSpan.FromHours(1)));
        _pauseRestartItem = Item("Pause until restart", () => PauseRequested?.Invoke(null));
        _resumeItem = Item("Resume", () => ResumeRequested?.Invoke());
        _menu.Items.Add(_pauseHourItem);
        _menu.Items.Add(_pauseRestartItem);
        _menu.Items.Add(_resumeItem);

        _awakeHourItem = new ToolStripMenuItem(
            "Keep awake for 1 hour", null, (_, _) => AwakeRequested?.Invoke(AwakeMode.Timed, TimeSpan.FromHours(1), _state.KeepScreenOn))
        { ForeColor = _menu.ForeColor };
        _awakeRestartItem = new ToolStripMenuItem(
            "Keep awake until restart", null, (_, _) => AwakeRequested?.Invoke(AwakeMode.Indefinite, null, _state.KeepScreenOn))
        { ForeColor = _menu.ForeColor };
        _keepScreenItem = new ToolStripMenuItem(
            "Keep screen on",
            null,
            (_, _) =>
            {
                bool keepScreen = !_state.KeepScreenOn;
                var mode = _state.AwakeMode;
                TimeSpan? remaining = _state.AwakeUntil is { } until ? until - DateTimeOffset.Now : null;
                AwakeRequested?.Invoke(mode, remaining, keepScreen);
            })
        { CheckOnClick = false, ForeColor = _menu.ForeColor };
        _menu.Items.Add(_awakeHourItem);
        _menu.Items.Add(_awakeRestartItem);
        _menu.Items.Add(Item("Don’t keep awake", () => AwakeRequested?.Invoke(AwakeMode.Off, null, _state.KeepScreenOn)));
        _menu.Items.Add(_keepScreenItem);

        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(Item("Open log folder", AppLog.OpenFolder));
        _menu.Items.Add(Item("Exit", () => ExitRequested?.Invoke()));

        _icon = new NotifyIcon
        {
            Icon = _activeIcon,
            Visible = true,
            Text = "Power Plan Switcher",
            ContextMenuStrip = _menu,
        };

        _icon.MouseClick += (_, args) =>
        {
            if (args.Button == MouseButtons.Left)
            {
                OpenSettingsRequested?.Invoke();
            }
        };

        // Explorer restart (or crash) drops tray icons. Re-register ours when
        // the taskbar is recreated, or the app would run icon-less. Best
        // effort: a window-handle failure must never take the tray down.
        TaskbarCreatedWindow? taskbarWindow = null;
        try
        {
            taskbarWindow = new TaskbarCreatedWindow(() =>
            {
                try
                {
                    _icon.Visible = false;
                    _icon.Visible = true;
                }
                catch (Exception)
                {
                }
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn("taskbar-created listener unavailable: " + ex.Message);
        }

        _taskbarWindow = taskbarWindow;

        _state.Changed += Refresh;

        // Pick up power-mode changes made in Windows Settings since the last refresh.
        _menu.Opening += (_, _) => RefreshPowerModes();

        // The window re-themes live; follow along so the menu never disagrees
        // with it after a mid-session theme change.
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Refresh();
    }

    /// <summary>Raised when the user asks to see the settings window.</summary>
    public event Action? OpenSettingsRequested;

    /// <summary>Raised when the user asks to see the log pane.</summary>
    public event Action? OpenLogRequested;

    /// <summary>Raised with a plan to force, or null for automatic.</summary>
    public event Action<Guid?>? ForcePlanRequested;

    /// <summary>Raised with a duration, or null for "until restart".</summary>
    public event Action<TimeSpan?>? PauseRequested;

    public event Action? ResumeRequested;

    /// <summary>Raised with a keep-awake mode, its duration (timed), and keep-screen-on.</summary>
    public event Action<AwakeMode, TimeSpan?, bool>? AwakeRequested;

    /// <summary>Raised with a power mode to set for the current power source.</summary>
    public event Action<PowerMode>? PowerModeRequested;

    /// <summary>Raised when the user asks to install the pending update.</summary>
    public event Action? UpdateRequested;

    /// <summary>Raised when the user asks for a manual update check.</summary>
    public event Action? CheckUpdateRequested;

    public event Action? ExitRequested;

    /// <summary>A one-time hint that the app lives in the notification area.</summary>
    public void ShowWelcome()
    {
        try
        {
            _icon.ShowBalloonTip(
                6000,
                "Power Plan Switcher",
                "Running in the notification area. Left-click the icon for settings.",
                ToolTipIcon.Info);
        }
        catch (Exception)
        {
        }
    }

    private ToolStripMenuItem Item(string text, Action action)
    {
        var item = new ToolStripMenuItem(text, null, (_, _) => action());
        item.ForeColor = _menu.ForeColor;
        return item;
    }

    private ToolStripMenuItem PowerModeItem(PowerMode mode)
    {
        var item = new ToolStripMenuItem(Core.PowerModes.DisplayName(mode))
        {
            CheckOnClick = false,
            ForeColor = _menu.ForeColor,
        };
        item.Click += (_, _) => PowerModeRequested?.Invoke(mode);
        return item;
    }

    /// <summary>
    /// Reflects the user-configured power mode for the current power source:
    /// check mark on the active mode, submenu disabled where the Windows 11
    /// APIs are missing. Called on refresh and whenever the menu opens so
    /// changes made in Windows Settings show up promptly.
    /// </summary>
    private void RefreshPowerModes()
    {
        bool available = PowerModeApi.IsAvailable;
        _powerModeMenu.Enabled = available;
        _powerModeMenu.Text = available ? "Power mode" : "Power mode (Windows 11 only)";

        bool onAc = _state.Target?.PowerSource != Core.PowerSource.Battery;
        PowerMode? current = available ? PowerModeApi.GetCurrentMode(onAc) : null;

        _powerModeEfficiencyItem.Checked = current == PowerMode.BestEfficiency;
        _powerModeBalancedItem.Checked = current == PowerMode.Balanced;
        _powerModePerformanceItem.Checked = current == PowerMode.BestPerformance;
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is not (UserPreferenceCategory.General
            or UserPreferenceCategory.Accessibility
            or UserPreferenceCategory.Color))
        {
            return;
        }

        // SystemEvents raises on its own thread; the menu belongs to the UI thread.
        if (_uiContext is null)
        {
            ApplyMenuTheme();
            return;
        }

        _uiContext.Post(_ => ApplyMenuTheme(), null);
    }

    /// <summary>Matches the menu renderer and text color to the current theme.</summary>
    private void ApplyMenuTheme()
    {
        bool dark = ThemeManager.UseDarkSurfaces();

        if (dark == _darkMenu)
        {
            return;
        }

        _darkMenu = dark;

        if (dark)
        {
            _menu.Renderer = new DarkMenuRenderer();
            _menu.ForeColor = DarkMenuText;
        }
        else
        {
            _menu.Renderer = null;
            _menu.ForeColor = SystemColors.ControlText;
        }

        RecolorMenuItems();
    }

    private void RecolorMenuItems()
    {
        Color text = _menu.ForeColor;

        foreach (ToolStripItem item in _menu.Items)
        {
            item.ForeColor = text;
        }

        if (_forceMenu is not null)
        {
            foreach (ToolStripItem item in _forceMenu.DropDownItems)
            {
                item.ForeColor = text;
            }
        }

        if (_powerModeMenu is not null)
        {
            foreach (ToolStripItem item in _powerModeMenu.DropDownItems)
            {
                item.ForeColor = text;
            }
        }
    }

    private void Refresh()
    {
        try
        {
            _icon.Text = TrimTooltip(BuildTooltip());
            _headerItem.Text = BuildHeaderText();
            _icon.Icon = PickIcon();

            _autoItem.Checked = _state.ForcedPlan is null;
            _pauseHourItem.Enabled = !_state.Paused;
            _pauseRestartItem.Enabled = !_state.Paused;
            _resumeItem.Enabled = _state.Paused;
            _awakeHourItem.Checked = _state.AwakeMode == AwakeMode.Timed;
            _awakeRestartItem.Checked = _state.AwakeMode == AwakeMode.Indefinite;
            _keepScreenItem.Checked = _state.KeepScreenOn;

            RebuildForceMenuIfNeeded();
            UpdateForceChecks();
            RefreshPowerModes();

            if (_state.PendingUpdate is { } pending)
            {
                _updateItem.Text = $"Update to {pending.Version}...";
                _updateItem.Visible = true;

                if (_lastUpdateBalloon != pending.Version)
                {
                    _lastUpdateBalloon = pending.Version;
                    _icon.ShowBalloonTip(
                        5000,
                        "Power Plan Switcher",
                        $"Version {pending.Version} is available. Use Update on the tray menu to install it.",
                        ToolTipIcon.Info);
                }
            }
            else
            {
                _updateItem.Visible = false;
            }

            if (_state.LastProblem is null)
            {
                _lastBalloonedProblem = null;
            }
            else if (_state.LastProblem != _lastBalloonedProblem)
            {
                _lastBalloonedProblem = _state.LastProblem;
                _icon.ShowBalloonTip(5000, "Power Plan Switcher", _state.LastProblem, ToolTipIcon.Warning);
            }

            // Manual check results ("You're up to date." / "Could not check...") are set
            // only by forced checks; balloon them so tray-initiated checks give feedback
            // even with Settings closed. A new "Checking..." re-arms the balloon.
            if (_state.UpdateStatus == "Checking for updates...")
            {
                _lastBalloonedUpdateStatus = null;
            }
            else if ((_state.UpdateStatus == "You're up to date."
                        || _state.UpdateStatus == "Could not check for updates.")
                     && _state.UpdateStatus != _lastBalloonedUpdateStatus)
            {
                _lastBalloonedUpdateStatus = _state.UpdateStatus;
                _icon.ShowBalloonTip(5000, "Power Plan Switcher", _state.UpdateStatus, ToolTipIcon.Info);
            }

            var latestSwitch = _state.History.Count > 0 ? _state.History[^1] : null;
            if (TrayNotification.ShouldNotify(latestSwitch, _state.Config.NotificationsEnabled, _lastNotifiedSwitchAt))
            {
                _lastNotifiedSwitchAt = latestSwitch!.At;
                _icon.ShowBalloonTip(
                    5000,
                    "Power Plan Switcher",
                    $"{latestSwitch.PlanName} — {latestSwitch.Reason}",
                    ToolTipIcon.Info);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("tray refresh failed: " + ex);
        }
    }

    private void RebuildForceMenuIfNeeded()
    {
        string key = _state.PlansKey;

        if (key == _lastPlanKey)
        {
            return;
        }

        _lastPlanKey = key;
        _forceMenu.DropDownItems.Clear();

        if (_state.Plans.Count == 0)
        {
            _forceMenu.DropDownItems.Add(new ToolStripMenuItem("No plans found") { Enabled = false });
            return;
        }

        foreach (PowerPlanInfo plan in _state.Plans)
        {
            var item = new ToolStripMenuItem(plan.Name)
            {
                Tag = plan.Guid,
                ForeColor = _menu.ForeColor,
            };
            item.Click += (_, _) => ForcePlanRequested?.Invoke(plan.Guid);
            _forceMenu.DropDownItems.Add(item);
        }
    }

    private void UpdateForceChecks()
    {
        foreach (ToolStripItem item in _forceMenu.DropDownItems)
        {
            if (item is ToolStripMenuItem menuItem && menuItem.Tag is Guid guid)
            {
                menuItem.Checked = _state.ForcedPlan == guid;
            }
        }
    }

    private Icon PickIcon()
    {
        if (_state.Paused)
        {
            return _pausedIcon;
        }

        if (_state.ForcedPlan is not null)
        {
            return _boostIcon;
        }

        return _state.Target?.Activity == Core.Activity.Idle ? _idleIcon : _activeIcon;
    }

    /// <summary>The menu header stays short; the tooltip carries the detail.</summary>
    private string BuildHeaderText()
    {
        string plan = _state.ActivePlan?.Name ?? "no plan active";

        if (_state.Paused)
        {
            return $"{plan} (paused)";
        }

        return _state.ForcedPlan is null ? plan : $"{plan} (forced)";
    }

    private string BuildTooltip()
    {
        string plan = _state.ActivePlan?.Name ?? "no plan active";

        if (_state.Paused)
        {
            return $"{plan} (paused)";
        }

        string mode = _state.ForcedPlan is null ? "auto" : "forced";

        if (_state.Target is null)
        {
            return $"{plan} ({mode})";
        }

        string activity = _state.Target.Activity == Core.Activity.Idle ? "idle" : "active";
        string power = _state.Target.PowerSource switch
        {
            Core.PowerSource.Battery => "on battery",
            Core.PowerSource.Ac => "on AC",
            _ => "power source unknown",
        };

        return $"{plan}: {activity}, {power} ({mode})";
    }

    /// <summary>Truncates to what NotifyIcon.Text allows (127 characters).</summary>
    private static string TrimTooltip(string text)
    {
        if (text.Length <= 127)
        {
            return text;
        }

        string cut = text[..127];

        if (char.IsHighSurrogate(cut[^1]))
        {
            cut = cut[..^1];
        }

        return cut;
    }

    public void Dispose()
    {
        try
        {
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
        }
        catch (Exception)
        {
        }

        try
        {
            _state.Changed -= Refresh;
        }
        catch (Exception)
        {
        }

        try
        {
            _icon.Visible = false;
            _icon.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _menu.Dispose();
        }
        catch (Exception)
        {
        }

        try
        {
            _taskbarWindow?.Dispose();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>
    /// Invisible window that hears the "TaskbarCreated" broadcast Explorer sends
    /// after a restart, so the tray icon can be re-registered.
    /// </summary>
    private sealed class TaskbarCreatedWindow : NativeWindow, IDisposable
    {
        private static readonly uint TaskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");
        private readonly Action _onCreated;

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, ExactSpelling = true)]
        private static extern uint RegisterWindowMessage(string lpString);

        public TaskbarCreatedWindow(Action onCreated)
        {
            _onCreated = onCreated;
            // A null class name makes CreateWindowEx fail; "Static" is a
            // built-in class that is always registered.
            CreateHandle(new CreateParams { ClassName = "Static" });
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == TaskbarCreatedMessage)
            {
                _onCreated();
            }

            base.WndProc(ref m);
        }

        public void Dispose() => DestroyHandle();
    }

    /// <summary>Paints the tray menu in the same dark palette as the window.</summary>
    private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
    {
        public DarkMenuRenderer()
            : base(new DarkColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled
                ? Color.FromArgb(0xF2, 0xF2, 0xF4)
                : Color.FromArgb(0xA6, 0xAB, 0xB5);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == false
                ? Color.FromArgb(0xA6, 0xAB, 0xB5)
                : Color.FromArgb(0xF2, 0xF2, 0xF4);
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            Rectangle box = e.ImageRectangle;
            if (box.Width <= 0 || box.Height <= 0)
            {
                base.OnRenderItemCheck(e);
                return;
            }

            using var pen = new Pen(Color.FromArgb(0x4C, 0x9B, 0xE8), 2);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawLines(pen, new[]
            {
                new Point(box.Left + 3, box.Top + (box.Height / 2)),
                new Point(box.Left + (box.Width / 2), box.Bottom - 3),
                new Point(box.Right - 2, box.Top + 3),
            });
        }
    }

    private sealed class DarkColorTable : ProfessionalColorTable
    {
        private static readonly Color Surface = Color.FromArgb(0x2A, 0x2A, 0x2E);
        private static readonly Color SurfaceHover = Color.FromArgb(0x33, 0x34, 0x3A);

        public override Color ToolStripDropDownBackground => Surface;

        public override Color ImageMarginGradientBegin => Surface;

        public override Color ImageMarginGradientMiddle => Surface;

        public override Color ImageMarginGradientEnd => Surface;

        public override Color MenuBorder => Color.FromArgb(0x3A, 0x3B, 0x41);

        public override Color MenuItemBorder => Color.FromArgb(0x3A, 0x3B, 0x41);

        public override Color MenuItemSelected => SurfaceHover;

        public override Color MenuItemSelectedGradientBegin => SurfaceHover;

        public override Color MenuItemSelectedGradientEnd => SurfaceHover;

        public override Color CheckBackground => SurfaceHover;

        public override Color CheckSelectedBackground => SurfaceHover;

        public override Color SeparatorDark => Color.FromArgb(0x3A, 0x3B, 0x41);

        public override Color SeparatorLight => Color.FromArgb(0x3A, 0x3B, 0x41);
    }
}
