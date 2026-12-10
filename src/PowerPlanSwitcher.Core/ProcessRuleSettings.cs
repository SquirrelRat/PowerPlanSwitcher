namespace PowerPlanSwitcher.Core;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Optional process-presence override: while the named process is running,
/// switch to <see cref="Plan"/>. A null plan or empty name makes the rule inert.
/// </summary>
public sealed class ProcessRuleSettings
{
    public bool Enabled { get; set; }

    /// <summary>Process name to watch, with or without the `.exe` extension.</summary>
    public string ProcessName { get; set; } = "";

    /// <summary>Plan to switch to while the process runs, or null for no override.</summary>
    public Guid? Plan { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>Normalises a process name for comparison: trimmed, lower-case, no `.exe`.</summary>
    public static string Normalize(string? name)
    {
        string n = (name ?? "").Trim().ToLowerInvariant();
        return n.EndsWith(".exe", StringComparison.Ordinal) ? n[..^4] : n;
    }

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
}
