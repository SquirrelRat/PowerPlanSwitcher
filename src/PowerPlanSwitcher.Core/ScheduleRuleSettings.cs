namespace PowerPlanSwitcher.Core;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Optional time-of-day override: while the local time is inside the window
/// [StartMinutes, EndMinutes), switch to <see cref="Plan"/>. A window whose
/// end is before its start wraps past midnight (22:00–06:00). Equal start and
/// end means the window is always active. Values clamp to 0–1439.
/// Priority: below the battery-low and process rules, above the rules grid.
/// </summary>
public sealed class ScheduleRuleSettings
{
    private int _startMinutes;
    private int _endMinutes;

    public bool Enabled { get; set; }

    /// <summary>Minutes after midnight the window starts (0–1439).</summary>
    public int StartMinutes
    {
        get => _startMinutes;
        set => _startMinutes = Math.Clamp(value, 0, 1439);
    }

    /// <summary>Minutes after midnight the window ends (exclusive, 0–1439). Before start = wraps midnight.</summary>
    public int EndMinutes
    {
        get => _endMinutes;
        set => _endMinutes = Math.Clamp(value, 0, 1439);
    }

    /// <summary>Plan to use inside the window, or null for no override.</summary>
    public Guid? Plan { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }

    /// <summary>True when this rule could ever fire (enabled with a plan).</summary>
    public bool IsConfigured => Enabled && Plan is not null;

    /// <summary>True when the local time falls inside the window.</summary>
    public bool IsActiveAt(DateTimeOffset now) => IsActiveAt(now.TimeOfDay);

    /// <summary>True when the time of day falls inside the window.</summary>
    public bool IsActiveAt(TimeSpan timeOfDay)
    {
        int t = (int)timeOfDay.TotalMinutes;
        if (StartMinutes == EndMinutes)
        {
            return true; // zero-length window means "always"
        }

        return StartMinutes < EndMinutes
            ? t >= StartMinutes && t < EndMinutes
            : t >= StartMinutes || t < EndMinutes;
    }

    /// <summary>Reason text for the switch history, e.g. "schedule 22:00–06:00".</summary>
    public string Reason() => $"schedule {Format(StartMinutes)}–{Format(EndMinutes)}";

    /// <summary>Minutes-after-midnight as HH:mm.</summary>
    public static string Format(int minutes) =>
        $"{minutes / 60:D2}:{minutes % 60:D2}";
}
