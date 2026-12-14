namespace PowerPlanSwitcher.Core;

/// <summary>What a CLI invocation asks the tray app (or the OS directly) to do.</summary>
public enum CliVerb
{
    List,
    Set,
    Cycle,
    Pause,
    Resume,
    Status,
    PowerMode,
    Show,
    Help,
}

/// <summary>
/// A parsed CLI request. <see cref="Argument"/> carries the guid-or-name for
/// <see cref="CliVerb.Set"/>; <see cref="PauseMinutes"/> is null for
/// pause-until-restart; <see cref="Mode"/> carries the parsed power mode.
/// </summary>
public sealed record CliRequest(
    CliVerb Verb,
    string? Argument = null,
    int? PauseMinutes = null,
    PowerMode? Mode = null)
{
    /// <summary>
    /// The one-line pipe protocol form sent to a running instance, e.g.
    /// <c>set 381b4222-…</c> or <c>pause 30</c>. Parseable by
    /// <see cref="CliParser.TryParseLine"/>.
    /// </summary>
    public string ToPipeLine() => Verb switch
    {
        CliVerb.List => "list",
        CliVerb.Cycle => "cycle",
        CliVerb.Resume => "resume",
        CliVerb.Status => "status",
        CliVerb.Show => "show",
        CliVerb.Set => "set " + Argument,
        CliVerb.Pause => PauseMinutes is { } minutes ? $"pause {minutes}" : "pause",
        CliVerb.PowerMode => "power-mode " + CliParser.PowerModeToken(Mode!.Value),
        _ => "help",
    };
}

/// <summary>
/// Parses CLI arguments for the tray exe. Pure and testable; execution lives
/// in the app. Exit-code convention (documented in <see cref="Usage"/>):
/// 0 success, 1 the command ran but failed, 2 usage error / no running
/// instance for an instance-only command.
/// </summary>
public static class CliParser
{
    public const string Usage = """
        Power Plan Switcher command line

        Usage: PowerPlanSwitcher.exe <command> [arguments]

          --list                              List power plans (JSON, active marked)
          --set <guid-or-name>                Make a plan active (pins it like tray Force)
          --cycle                             Cycle to the next plan (pins it)
          --pause [minutes]                   Pause automatic switching; without minutes,
                                              until resumed or the app restarts
          --resume                            Resume automatic switching
          --status                            JSON status of the running instance
          --power-mode <mode>                 Set Windows 11 power mode for the current
                                              source: efficiency | balanced | performance
          --show                              Show the settings window
          --help                              This text

        Values may also be written --set=<value>. Plan names with spaces need
        no quoting: --set High performance works.

        When the tray app is running, commands act on it (pause/cycle/status
        need it). When it is not, --list, --set and --power-mode talk to
        Windows directly and exit.

        Exit codes: 0 ok, 1 command failed, 2 usage error / app not running.
        """;

    public static bool TryParse(string[] args, out CliRequest? request, out string? error)
    {
        request = null;
        error = null;

        if (args.Length == 0)
        {
            error = "No command given.";
            return false;
        }

        string head = args[0];
        string? inlineValue = null;

        // Support --verb=value in addition to --verb value.
        int eq = head.IndexOf('=');
        if (eq > 0 && head.StartsWith("--", StringComparison.Ordinal))
        {
            inlineValue = head[(eq + 1)..];
            head = head[..eq];
        }

        var rest = new List<string>();
        if (inlineValue is not null)
        {
            rest.Add(inlineValue);
        }

        rest.AddRange(args.Skip(1));

        switch (head)
        {
            case "--help":
            case "-h":
            case "-help":
            case "help":
                if (rest.Count > 0) { error = "'--help' takes no arguments."; return false; }
                request = new CliRequest(CliVerb.Help);
                return true;

            case "--list":
                if (rest.Count > 0) { error = "'--list' takes no arguments."; return false; }
                request = new CliRequest(CliVerb.List);
                return true;

            case "--cycle":
                if (rest.Count > 0) { error = "'--cycle' takes no arguments."; return false; }
                request = new CliRequest(CliVerb.Cycle);
                return true;

            case "--resume":
                if (rest.Count > 0) { error = "'--resume' takes no arguments."; return false; }
                request = new CliRequest(CliVerb.Resume);
                return true;

            case "--status":
                if (rest.Count > 0) { error = "'--status' takes no arguments."; return false; }
                request = new CliRequest(CliVerb.Status);
                return true;

            case "--show":
                if (rest.Count > 0) { error = "'--show' takes no arguments."; return false; }
                request = new CliRequest(CliVerb.Show);
                return true;

            case "--set":
                if (rest.Count == 0 || string.IsNullOrWhiteSpace(string.Join(" ", rest)))
                {
                    error = "'--set' needs a plan GUID or name, e.g. --set 381b4222-f694-41f0-9685-ff5bb260df2e";
                    return false;
                }

                request = new CliRequest(CliVerb.Set, Argument: string.Join(" ", rest).Trim());
                return true;

            case "--pause":
                if (rest.Count == 0)
                {
                    request = new CliRequest(CliVerb.Pause);
                    return true;
                }

                if (rest.Count > 1)
                {
                    error = "'--pause' takes at most one argument: minutes.";
                    return false;
                }

                if (!int.TryParse(rest[0], out int minutes) || minutes <= 0)
                {
                    error = $"'--pause' minutes must be a positive whole number, got '{rest[0]}'.";
                    return false;
                }

                request = new CliRequest(CliVerb.Pause, PauseMinutes: minutes);
                return true;

            case "--power-mode":
                if (rest.Count == 0)
                {
                    error = "'--power-mode' needs efficiency, balanced, or performance.";
                    return false;
                }

                string joined = string.Join(" ", rest).Trim();
                if (!TryParsePowerMode(joined, out PowerMode mode))
                {
                    error = $"Unknown power mode '{joined}'. Use efficiency, balanced, or performance.";
                    return false;
                }

                request = new CliRequest(CliVerb.PowerMode, Mode: mode);
                return true;

            default:
                error = $"Unknown command '{args[0]}'.";
                return false;
        }
    }

    /// <summary>Parses one pipe-protocol line such as "set High performance".</summary>
    public static bool TryParseLine(string? line, out CliRequest? request, out string? error)
    {
        request = null;
        error = null;

        string text = line?.Trim() ?? "";
        if (text.Length == 0)
        {
            error = "Empty command.";
            return false;
        }

        int split = text.IndexOfAny(new[] { ' ', '\t' });
        string verb = split < 0 ? text : text[..split];
        string remainder = split < 0 ? "" : text[(split + 1)..].Trim();

        string[] args = verb switch
        {
            "list" => new[] { "--list" },
            "cycle" => new[] { "--cycle" },
            "resume" => new[] { "--resume" },
            "status" => new[] { "--status" },
            "show" => new[] { "--show" },
            "help" => new[] { "--help" },
            "set" => remainder.Length == 0 ? new[] { "--set" } : new[] { "--set", remainder },
            "pause" => remainder.Length == 0 ? new[] { "--pause" } : new[] { "--pause", remainder },
            "power-mode" => remainder.Length == 0
                ? new[] { "--power-mode" }
                : new[] { "--power-mode", remainder },
            _ => Array.Empty<string>(),
        };

        if (args.Length == 0)
        {
            error = $"Unknown command '{verb}'.";
            return false;
        }

        return TryParse(args, out request, out error);
    }

    /// <summary>Canonical pipe/CLI token for a power mode.</summary>
    public static string PowerModeToken(PowerMode mode) => mode switch
    {
        PowerMode.BestEfficiency => "efficiency",
        PowerMode.BestPerformance => "performance",
        _ => "balanced",
    };

    public static bool TryParsePowerMode(string? text, out PowerMode mode)
    {
        mode = PowerMode.Balanced;
        switch ((text ?? "").Trim().ToLowerInvariant())
        {
            case "efficiency":
            case "best-efficiency":
            case "bestefficiency":
            case "best efficiency":
            case "power-saver":
            case "powersaver":
                mode = PowerMode.BestEfficiency;
                return true;
            case "balanced":
            case "normal":
                mode = PowerMode.Balanced;
                return true;
            case "performance":
            case "best-performance":
            case "bestperformance":
            case "best performance":
            case "high-performance":
                mode = PowerMode.BestPerformance;
                return true;
            default:
                return false;
        }
    }
}
