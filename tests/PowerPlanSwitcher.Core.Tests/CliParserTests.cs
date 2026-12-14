namespace PowerPlanSwitcher.Core.Tests;

public sealed class CliParserTests
{
    private static CliRequest Parse(params string[] args)
    {
        Assert.True(CliParser.TryParse(args, out CliRequest? request, out string? error), error);
        return request!;
    }

    [Fact]
    public void ParsesEveryVerb()
    {
        Assert.Equal(CliVerb.List, Parse("--list").Verb);
        Assert.Equal(CliVerb.Cycle, Parse("--cycle").Verb);
        Assert.Equal(CliVerb.Resume, Parse("--resume").Verb);
        Assert.Equal(CliVerb.Status, Parse("--status").Verb);
        Assert.Equal(CliVerb.Show, Parse("--show").Verb);
        Assert.Equal(CliVerb.Help, Parse("--help").Verb);
        Assert.Equal(CliVerb.Help, Parse("-h").Verb);
    }

    [Fact]
    public void Set_AcceptsGuidAndSpacedNamesAndEqualsForm()
    {
        Assert.Equal("381b4222-f694-41f0-9685-ff5bb260df2e",
            Parse("--set", "381b4222-f694-41f0-9685-ff5bb260df2e").Argument);
        Assert.Equal("High performance", Parse("--set", "High", "performance").Argument);
        Assert.Equal("Balanced", Parse("--set=Balanced").Argument);
    }

    [Fact]
    public void Pause_OptionalMinutes()
    {
        Assert.Null(Parse("--pause").PauseMinutes);
        Assert.Equal(30, Parse("--pause", "30").PauseMinutes);
        Assert.Equal(45, Parse("--pause=45").PauseMinutes);
    }

    [Fact]
    public void PowerMode_AliasesAndCase()
    {
        Assert.Equal(PowerMode.BestEfficiency, Parse("--power-mode", "efficiency").Mode);
        Assert.Equal(PowerMode.BestEfficiency, Parse("--power-mode", "Best-Efficiency").Mode);
        Assert.Equal(PowerMode.Balanced, Parse("--power-mode", "BALANCED").Mode);
        Assert.Equal(PowerMode.BestPerformance, Parse("--power-mode", "performance").Mode);
        Assert.Equal(PowerMode.BestPerformance, Parse("--power-mode=Best Performance").Mode);
    }

    [Fact]
    public void InvalidInputs_AreErrors()
    {
        string[][] cases =
        {
            new[] { "--bogus" },
            new[] { "--set" },
            new[] { "--power-mode" },
            new[] { "--power-mode", "ludicrous" },
            new[] { "--pause", "0" },
            new[] { "--pause", "-5" },
            new[] { "--pause", "soon" },
            new[] { "--pause", "1", "2" },
            new[] { "--list", "extra" },
            Array.Empty<string>(),
        };

        foreach (string[] args in cases)
        {
            Assert.False(CliParser.TryParse(args, out CliRequest? request, out string? error),
                string.Join(" ", args));
            Assert.Null(request);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    [Fact]
    public void PipeLine_RoundTrips()
    {
        foreach (CliRequest original in new[]
        {
            new CliRequest(CliVerb.List),
            new CliRequest(CliVerb.Set, Argument: "High performance"),
            new CliRequest(CliVerb.Pause),
            new CliRequest(CliVerb.Pause, PauseMinutes: 15),
            new CliRequest(CliVerb.PowerMode, Mode: PowerMode.BestEfficiency),
            new CliRequest(CliVerb.Status),
        })
        {
            Assert.True(CliParser.TryParseLine(original.ToPipeLine(), out CliRequest? parsed, out string? error), error);
            Assert.Equal(original, parsed);
        }
    }

    [Fact]
    public void PipeLine_UnknownIsError()
    {
        Assert.False(CliParser.TryParseLine("dance", out _, out string? error));
        Assert.Contains("dance", error ?? "");
    }
}
