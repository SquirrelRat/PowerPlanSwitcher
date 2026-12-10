namespace PowerPlanSwitcher.Core;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>Everything the app persists between runs.</summary>
public sealed class AppConfig
{
    public const int CurrentVersion = 1;

    public const int DefaultScanIntervalSeconds = 2;
    public const int MinScanIntervalSeconds = 1;
    public const int MaxScanIntervalSeconds = 60;

    private bool _startWithWindows;
    private bool _checkForUpdates = true;
    private int _scanIntervalSeconds = DefaultScanIntervalSeconds;

    /// <summary>Bumped when the on-disk shape changes in a breaking way.</summary>
    public int Version { get; set; } = CurrentVersion;

    public PlanRules Rules { get; set; } = new();

    public IdleSettings Idle { get; set; } = new();

    /// <summary>Optional low-battery override. Off by default.</summary>
    public BatteryRuleSettings Battery { get; set; } = new();

    /// <summary>Optional process-presence override. Off by default.</summary>
    public ProcessRuleSettings ProcessRule { get; set; } = new();

    /// <summary>Whether tray notifications are shown for the app's own switches.</summary>
    public bool NotificationsEnabled { get; set; }

    /// <summary>Whether Ctrl+Alt+P cycles plans from anywhere (sticky forced plan).</summary>
    public bool HotkeyEnabled { get; set; }

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set => _startWithWindows = value;
    }

    /// <summary>Whether the app may contact GitHub to look for a newer release.</summary>
    public bool CheckForUpdates
    {
        get => _checkForUpdates;
        set => _checkForUpdates = value;
    }

    /// <summary>
    /// How often the app scans for changes, in seconds. Clamped to 1-60.
    /// </summary>
    public int ScanIntervalSeconds
    {
        get => _scanIntervalSeconds;
        set => _scanIntervalSeconds = Math.Clamp(
            value,
            MinScanIntervalSeconds,
            MaxScanIntervalSeconds);
    }

    /// <summary>The config the app uses on a first run or a broken file.</summary>
    public static AppConfig CreateDefault() => new();

    /// <summary>
    /// Fields from newer versions that this version does not understand.
    /// Carried through untouched so a downgrade never destroys them.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
