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

    /// <summary>
    /// Ordered process-presence overrides; the first matching rule wins.
    /// Empty for a config that never had any (see <see cref="ProcessRule"/>).
    /// </summary>
    public List<ProcessRuleSettings> ProcessRules { get; set; } = new();

    /// <summary>
    /// The first process rule — the one the settings window edits. Kept as a
    /// compatibility alias for the pre-list single <c>processRule</c> shape:
    /// reading it creates the first entry on demand, and it is never written
    /// to disk (only <see cref="ProcessRules"/> is).
    /// </summary>
    [JsonIgnore]
    public ProcessRuleSettings ProcessRule
    {
        get
        {
            if (ProcessRules.Count == 0)
            {
                ProcessRules.Add(new ProcessRuleSettings());
            }

            return ProcessRules[0];
        }
        set
        {
            if (ProcessRules.Count == 0)
            {
                ProcessRules.Add(value);
            }
            else
            {
                ProcessRules[0] = value;
            }
        }
    }

    /// <summary>Optional time-of-day window override. Off by default.</summary>
    public ScheduleRuleSettings Schedule { get; set; } = new();

    /// <summary>Whether tray notifications are shown for the app's own switches.</summary>
    public bool NotificationsEnabled { get; set; }

    /// <summary>Whether the configured chord cycles plans from anywhere (sticky forced plan).</summary>
    public bool HotkeyEnabled { get; set; }

    private uint _hotkeyModifiers = HotkeyChord.Default.Modifiers;
    private uint _hotkeyVirtualKey = HotkeyChord.Default.VirtualKey;

    /// <summary>RegisterHotKey modifier bits for the chord (without MOD_NOREPEAT).</summary>
    public uint HotkeyModifiers
    {
        get => _hotkeyModifiers;
        set => _hotkeyModifiers = value & HotkeyChord.KnownModifierMask;
    }

    /// <summary>Virtual-key code for the chord. Zero is stored as the default key.</summary>
    public uint HotkeyVirtualKey
    {
        get => _hotkeyVirtualKey;
        set => _hotkeyVirtualKey = value == 0 ? HotkeyChord.Default.VirtualKey : value;
    }

    /// <summary>The configured hotkey chord, sanitised for use.</summary>
    [JsonIgnore]
    public HotkeyChord HotkeyChord => HotkeyChord.FromConfig(_hotkeyModifiers, _hotkeyVirtualKey);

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
