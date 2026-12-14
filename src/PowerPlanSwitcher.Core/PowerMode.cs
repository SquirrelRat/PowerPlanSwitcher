namespace PowerPlanSwitcher.Core;

/// <summary>
/// The Windows 11 "Power mode" slider positions (formerly "overlays").
/// These are not power plans: they bias CPU performance versus efficiency
/// on top of the active plan, and on Modern Standby laptops they are the
/// control users actually see.
/// </summary>
public enum PowerMode
{
    BestEfficiency,
    Balanced,
    BestPerformance,
}

/// <summary>
/// The well-known power-mode GUIDs (powrprof.h GUID_POWER_MODE_*).
/// Balanced is the empty GUID ("none").
/// </summary>
public static class PowerModes
{
    /// <summary>Best power efficiency: 961cc777-2547-4f9d-8174-7d86181b8a7a.</summary>
    public static readonly Guid BestEfficiencyGuid = new("961cc777-2547-4f9d-8174-7d86181b8a7a");

    /// <summary>Balanced (none): 00000000-0000-0000-0000-000000000000.</summary>
    public static readonly Guid BalancedGuid = Guid.Empty;

    /// <summary>Best performance: ded574b5-45a0-4f42-8737-46345c09c238.</summary>
    public static readonly Guid BestPerformanceGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    /// <summary>Every slider position, in slider order.</summary>
    public static IReadOnlyList<PowerMode> All { get; } = new[]
    {
        PowerMode.BestEfficiency,
        PowerMode.Balanced,
        PowerMode.BestPerformance,
    };

    public static Guid ToGuid(PowerMode mode) => mode switch
    {
        PowerMode.BestEfficiency => BestEfficiencyGuid,
        PowerMode.BestPerformance => BestPerformanceGuid,
        _ => BalancedGuid,
    };

    /// <summary>The mode for a GUID, or null when Windows reports something unexpected.</summary>
    public static PowerMode? FromGuid(Guid guid)
    {
        if (guid == BestEfficiencyGuid)
        {
            return PowerMode.BestEfficiency;
        }

        if (guid == BestPerformanceGuid)
        {
            return PowerMode.BestPerformance;
        }

        if (guid == BalancedGuid)
        {
            return PowerMode.Balanced;
        }

        return null;
    }

    /// <summary>Settings-app wording for the slider positions.</summary>
    public static string DisplayName(PowerMode mode) => mode switch
    {
        PowerMode.BestEfficiency => "Best efficiency",
        PowerMode.BestPerformance => "Best performance",
        _ => "Balanced",
    };
}
