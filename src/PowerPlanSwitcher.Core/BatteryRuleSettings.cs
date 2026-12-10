namespace PowerPlanSwitcher.Core;

using System.Text.Json;
using System.Text.Json.Serialization;

/// <summary>
/// Optional low-battery override: on battery and not charging, at or below
/// <see cref="LowPercent"/> charge, switch to <see cref="Plan"/>.
/// A null plan makes the rule inert.
/// </summary>
public sealed class BatteryRuleSettings
{
    public const int MinimumPercent = 5;
    public const int MaximumPercent = 95;
    public const int DefaultPercent = 30;

    private int _lowPercent = DefaultPercent;

    public bool Enabled { get; set; }

    /// <summary>Charge percent at or below which the rule trips. Clamped to 5-95.</summary>
    public int LowPercent
    {
        get => _lowPercent;
        set => _lowPercent = Math.Clamp(value, MinimumPercent, MaximumPercent);
    }

    /// <summary>Plan to switch to on low battery, or null for no override.</summary>
    public Guid? Plan { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
