using System.Diagnostics;
using System.IO;

namespace PowerPlanSwitcher.Platform;

/// <summary>
/// Tells which flavour of the exe is running. The release ships two: the
/// small framework-dependent one (needs the .NET Desktop Runtime, used by the
/// in-app updater) and a self-contained one (winget/portable, bundles the
/// runtime). The updater must install the matching flavour, or a self-contained
/// install would silently become runtime-dependent.
/// </summary>
public static class DeploymentInfo
{
    // Framework-dependent single-file exes are well under a few MB; a
    // self-contained single-file exe bundles the whole runtime (100+ MB).
    private const long SelfContainedSizeThreshold = 20L * 1024 * 1024;

    /// <summary>
    /// True when this process runs self-contained (runtime bundled). False
    /// when it cannot be told: the framework-dependent release is the default.
    /// </summary>
    public static bool IsSelfContained()
    {
        // Single-file (the release shape): the runtime is inside the exe, so
        // its size gives it away. Module inspection cannot see coreclr in a
        // self-contained single-file process (it is loaded from the bundle).
        try
        {
            if (Environment.ProcessPath is { } exe
                && new FileInfo(exe).Length > SelfContainedSizeThreshold)
            {
                return true;
            }
        }
        catch (Exception)
        {
        }

        // Multi-file layouts: a self-contained app has coreclr.dll next to the
        // exe, a framework-dependent one loads it from the shared runtime.
        try
        {
            foreach (ProcessModule module in Process.GetCurrentProcess().Modules)
            {
                if (!string.Equals(module.ModuleName, "coreclr.dll", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? path = module.FileName;
                return path is not null
                    && !path.Contains(
                        @"\shared\Microsoft.NETCore.App\",
                        StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception)
        {
            // Module enumeration can be blocked; assume the default flavour.
        }

        return false;
    }
}
