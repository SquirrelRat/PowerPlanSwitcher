using System.Runtime.InteropServices;
using PowerPlanSwitcher.Core;

namespace PowerPlanSwitcher.Platform;

/// <summary>
/// Wrapper over the documented Windows 11 user-configured power mode APIs in
/// powrprof.dll. These entry points do not exist on Windows 10, where the
/// import throws EntryPointNotFoundException at call time; every member here
/// fails safe (null / false) in that case. Never throws.
/// </summary>
public static class PowerModeApi
{
    private const uint ErrorSuccess = 0;

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetUserConfiguredACPowerMode(out Guid powerModeGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerGetUserConfiguredDCPowerMode(out Guid powerModeGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetUserConfiguredACPowerMode(ref Guid powerModeGuid);

    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSetUserConfiguredDCPowerMode(ref Guid powerModeGuid);

    private static bool? _available;

    /// <summary>
    /// True when the power-mode APIs exist on this OS (Windows 11). Probes the
    /// API call itself, not the GUID mapping: an OEM/future mode GUID that maps
    /// to no known mode must not disable the submenu on a capable machine.
    /// Detected once; cached.
    /// </summary>
    public static bool IsAvailable
    {
        get
        {
            _available ??= TryReadGuid(acPower: true, out _);
            return _available.Value;
        }
    }

    /// <summary>User-configured mode on AC, or null when unavailable/unreadable.</summary>
    public static PowerMode? GetAcMode() => TryGet(acPower: true);

    /// <summary>User-configured mode on battery, or null when unavailable/unreadable.</summary>
    public static PowerMode? GetDcMode() => TryGet(acPower: false);

    /// <summary>The mode for the given power source, or null when unavailable.</summary>
    public static PowerMode? GetCurrentMode(bool onAc) => TryGet(onAc);

    public static bool TrySetAcMode(PowerMode mode) => TrySet(mode, acPower: true);

    public static bool TrySetDcMode(PowerMode mode) => TrySet(mode, acPower: false);

    /// <summary>Sets the mode for the given power source; false when unsupported/failed.</summary>
    public static bool TrySetCurrentMode(PowerMode mode, bool onAc) => TrySet(mode, onAc);

    private static PowerMode? TryGet(bool acPower) =>
        TryReadGuid(acPower, out Guid guid) ? PowerModes.FromGuid(guid) : null;

    /// <summary>True when the OS answered; <paramref name="guid"/> may still be an unknown mode.</summary>
    private static bool TryReadGuid(bool acPower, out Guid guid)
    {
        guid = Guid.Empty;

        try
        {
            uint result = acPower
                ? PowerGetUserConfiguredACPowerMode(out guid)
                : PowerGetUserConfiguredDCPowerMode(out guid);
            return result == ErrorSuccess;
        }
        catch (Exception)
        {
            // EntryPointNotFound on Windows 10, or the OS refused.
            return false;
        }
    }

    private static bool TrySet(PowerMode mode, bool acPower)
    {
        try
        {
            Guid guid = PowerModes.ToGuid(mode);
            uint result = acPower
                ? PowerSetUserConfiguredACPowerMode(ref guid)
                : PowerSetUserConfiguredDCPowerMode(ref guid);

            return result == ErrorSuccess;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
