using System.Text.Json;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// Executes a parsed CLI request from a short-lived second process: over the
/// named pipe when the tray instance is running, otherwise directly against
/// the Windows power APIs for the verbs that do not need live app state
/// (list / set / power-mode). Returns the process exit code:
/// 0 ok, 1 command failed, 2 usage-level problem (app not running).
/// </summary>
public static class CliRunner
{
    public static int Run(CliRequest request)
    {
        string? response = CliPipeClient.TrySend(request.ToPipeLine());
        if (response is not null)
        {
            if (response.StartsWith("error:", StringComparison.Ordinal))
            {
                Console.Error.WriteLine(response["error:".Length..].Trim());
                return 1;
            }

            Console.WriteLine(response);
            return 0;
        }

        // No running instance: only stateless verbs can be served directly.
        return request.Verb switch
        {
            CliVerb.List => RunDirectList(),
            CliVerb.Set => RunDirectSet(request.Argument ?? ""),
            CliVerb.PowerMode => RunDirectPowerMode(request.Mode!.Value),
            _ => NotRunning(request.Verb),
        };
    }

    private static int NotRunning(CliVerb verb)
    {
        Console.Error.WriteLine(
            $"Power Plan Switcher is not running, and --{VerbToken(verb)} needs the running app " +
            "for live state. Start PowerPlanSwitcher.exe first, or use --list / --set / --power-mode.");
        return 2;
    }

    private static string VerbToken(CliVerb verb) => verb switch
    {
        CliVerb.Cycle => "cycle",
        CliVerb.Pause => "pause",
        CliVerb.Resume => "resume",
        CliVerb.Status => "status",
        CliVerb.Show => "show",
        _ => verb.ToString().ToLowerInvariant(),
    };

    // ---- Direct (no instance) execution -----------------------------------

    private static int RunDirectList()
    {
        var plans = new PowerPlanService();
        IReadOnlyList<PowerPlanInfo>? list = plans.ListPlans();
        if (list is null)
        {
            Console.Error.WriteLine("Could not read the power plans.");
            return 1;
        }

        Console.WriteLine(FormatPlanListJson(list, plans.GetActivePlan()?.Guid));
        return 0;
    }

    private static int RunDirectSet(string argument)
    {
        var plans = new PowerPlanService();
        IReadOnlyList<PowerPlanInfo>? list = plans.ListPlans();
        if (list is null)
        {
            Console.Error.WriteLine("Could not read the power plans.");
            return 1;
        }

        var (plan, error) = ResolvePlan(list, argument);
        if (error is not null)
        {
            Console.Error.WriteLine(error);
            return 1;
        }

        if (!plans.TryApply(plan!.Guid) || plans.GetActivePlan()?.Guid != plan.Guid)
        {
            Console.Error.WriteLine($"Could not activate plan '{plan.Name}'.");
            return 1;
        }

        Console.WriteLine($"Active plan is now {plan.Name} ({plan.Guid})");
        return 0;
    }

    private static int RunDirectPowerMode(PowerMode mode)
    {
        if (!PowerModeApi.IsAvailable)
        {
            Console.Error.WriteLine("Power modes are only available on Windows 11.");
            return 1;
        }

        using var probe = new SystemProbe();
        bool onAc = probe.GetPowerSource() != PowerSource.Battery;

        if (!PowerModeApi.TrySetCurrentMode(mode, onAc))
        {
            Console.Error.WriteLine("Setting the power mode failed.");
            return 1;
        }

        Console.WriteLine(
            $"Power mode set to {PowerModes.DisplayName(mode)} ({(onAc ? "AC" : "DC")})");
        return 0;
    }

    // ---- Shared helpers (also used by the running instance) ---------------

    /// <summary>JSON array of plans with the active one marked. Single line.</summary>
    public static string FormatPlanListJson(IReadOnlyList<PowerPlanInfo> plans, Guid? activeGuid)
    {
        var rows = plans.Select(p => new Dictionary<string, object?>
        {
            ["name"] = p.Name,
            ["guid"] = p.Guid.ToString(),
            ["active"] = p.Guid == activeGuid,
        }).ToList();

        return JsonSerializer.Serialize(rows);
    }

    /// <summary>
    /// Resolves a --set argument: a GUID first, then an exact (case-insensitive)
    /// plan name. Error when unknown or ambiguous.
    /// </summary>
    public static (PowerPlanInfo? Plan, string? Error) ResolvePlan(
        IReadOnlyList<PowerPlanInfo> plans, string argument)
    {
        string wanted = argument.Trim();

        if (Guid.TryParse(wanted, out Guid guid))
        {
            var byGuid = plans.FirstOrDefault(p => p.Guid == guid);
            return byGuid is not null
                ? (byGuid, null)
                : (null, $"No power plan with GUID {guid} exists on this PC.");
        }

        var matches = plans
            .Where(p => string.Equals(p.Name, wanted, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 1)
        {
            return (matches[0], null);
        }

        if (matches.Count > 1)
        {
            return (null, $"Plan name '{wanted}' is ambiguous; use its GUID instead.");
        }

        return (null,
            $"No power plan named '{wanted}'. Use --list to see the available plans.");
    }
}
