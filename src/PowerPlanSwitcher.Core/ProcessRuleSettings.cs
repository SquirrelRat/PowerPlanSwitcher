namespace PowerPlanSwitcher.Core;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>How a process rule decides the named program is "in use".</summary>
public enum ProcessRuleMode
{
    /// <summary>Matches while the process is running anywhere.</summary>
    Running,

    /// <summary>Matches only while the process owns the foreground window.</summary>
    Foreground,
}

/// <summary>
/// Optional process-presence override: while the named process matches
/// <see cref="Mode"/>, switch to <see cref="Plan"/>. A null plan or empty
/// name makes the rule inert. Rules are evaluated in list order; the first
/// matching rule wins.
/// </summary>
public sealed class ProcessRuleSettings
{
    public bool Enabled { get; set; }

    /// <summary>Running anywhere, or foreground window only.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public ProcessRuleMode Mode { get; set; } = ProcessRuleMode.Running;

    /// <summary>Process name to watch, with or without the `.exe` extension.</summary>
    public string ProcessName { get; set; } = "";

    /// <summary>Plan to switch to while the process matches, or null for no override.</summary>
    public Guid? Plan { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>Normalises a process name for comparison: trimmed, lower-case, no `.exe`.</summary>
    public static string Normalize(string? name)
    {
        string n = (name ?? "").Trim().ToLowerInvariant();
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n[..^4] : n;
    }

    /// <summary>True when this rule could ever fire (enabled, named, planned).</summary>
    public bool IsConfigured =>
        Enabled && Plan is not null && Normalize(ProcessName).Length > 0;

    /// <summary>True when enabled, configured, and <paramref name="running"/> (normalised names) contains the process.</summary>
    public bool Matches(IReadOnlySet<string>? running)
    {
        if (!Enabled || running is null)
        {
            return false;
        }

        string wanted = Normalize(ProcessName);
        return wanted.Length > 0 && running.Contains(wanted);
    }

    /// <summary>True when enabled, configured, and the foreground process (normalised) is the named one.</summary>
    public bool MatchesForeground(string? foregroundProcess)
    {
        if (!Enabled || string.IsNullOrEmpty(foregroundProcess))
        {
            return false;
        }

        string wanted = Normalize(ProcessName);
        return wanted.Length > 0
            && string.Equals(wanted, Normalize(foregroundProcess), StringComparison.Ordinal);
    }

    /// <summary>Dispatches on <see cref="Mode"/> against a snapshot.</summary>
    public bool MatchesSnapshot(SystemSnapshot snapshot) =>
        Mode == ProcessRuleMode.Foreground
            ? MatchesForeground(snapshot.ForegroundProcess)
            : Matches(snapshot.RunningProcesses);

    /// <summary>Reason text for the switch history, per mode.</summary>
    public string Reason() =>
        Mode == ProcessRuleMode.Foreground
            ? $"{Normalize(ProcessName)} in foreground"
            : $"{Normalize(ProcessName)} running";
}
