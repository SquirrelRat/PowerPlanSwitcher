namespace PowerPlanSwitcher.Core.Tests;

public sealed class ScheduleRuleSettingsTests
{
    private static DateTimeOffset At(int hour, int minute = 0) =>
        new(2026, 12, 14, hour, minute, 0, TimeSpan.Zero);

    [Fact]
    public void SameDayWindow_IsStartInclusiveEndExclusive()
    {
        var rule = new ScheduleRuleSettings { StartMinutes = 9 * 60, EndMinutes = 17 * 60 };

        Assert.False(rule.IsActiveAt(At(8, 59)));
        Assert.True(rule.IsActiveAt(At(9, 0)));
        Assert.True(rule.IsActiveAt(At(16, 59)));
        Assert.False(rule.IsActiveAt(At(17, 0)));
    }

    [Fact]
    public void WrapPastMidnight_Window()
    {
        var rule = new ScheduleRuleSettings { StartMinutes = 22 * 60, EndMinutes = 6 * 60 };

        Assert.True(rule.IsActiveAt(At(22, 30)));
        Assert.True(rule.IsActiveAt(At(0, 0)));
        Assert.True(rule.IsActiveAt(At(5, 59)));
        Assert.False(rule.IsActiveAt(At(6, 0)));
        Assert.False(rule.IsActiveAt(At(12, 0)));
        Assert.False(rule.IsActiveAt(At(21, 59)));
    }

    [Fact]
    public void EqualStartAndEnd_MeansAlways()
    {
        var rule = new ScheduleRuleSettings { StartMinutes = 600, EndMinutes = 600 };

        Assert.True(rule.IsActiveAt(At(0)));
        Assert.True(rule.IsActiveAt(At(10)));
        Assert.True(rule.IsActiveAt(At(23, 59)));
    }

    [Fact]
    public void ValuesClampToTheDay_AndFormatAndReason()
    {
        var rule = new ScheduleRuleSettings { StartMinutes = -5, EndMinutes = 5000 };

        Assert.Equal(0, rule.StartMinutes);
        Assert.Equal(1439, rule.EndMinutes);
        Assert.Equal("00:00", ScheduleRuleSettings.Format(0));
        Assert.Equal("23:59", ScheduleRuleSettings.Format(1439));
        Assert.Equal("schedule 09:30–17:00",
            new ScheduleRuleSettings { StartMinutes = 570, EndMinutes = 1020 }.Reason());
    }

    [Fact]
    public void ScheduleLayer_SitsBelowProcessAndAboveGrid()
    {
        var schedule = new ScheduleRuleSettings
        {
            Enabled = true,
            StartMinutes = 0,
            EndMinutes = 1439,
            Plan = WellKnownPlans.PowerSaver,
        };
        var snapshot = new SystemSnapshot(
            TimeSpan.Zero, false, false, PowerSource.Ac, null, false, false,
            new HashSet<string> { "devenv" });

        // Process rule wins over the schedule.
        var withProcess = RulesEngine.Resolve(
            snapshot, new IdleSettings(), new PlanRules { AcActive = WellKnownPlans.Balanced }, null,
            processRules: new[]
            {
                new ProcessRuleSettings { Enabled = true, ProcessName = "devenv", Plan = WellKnownPlans.HighPerformance },
            },
            schedule: schedule, now: At(12));
        Assert.Equal(WellKnownPlans.HighPerformance, withProcess.PlanGuid);

        // No process match: schedule wins over the grid.
        var scheduleOnly = RulesEngine.Resolve(
            snapshot, new IdleSettings(), new PlanRules { AcActive = WellKnownPlans.Balanced }, null,
            schedule: schedule, now: At(12));
        Assert.Equal(WellKnownPlans.PowerSaver, scheduleOnly.PlanGuid);
        Assert.Equal("schedule 00:00–23:59", scheduleOnly.Reason);

        // Outside the window the grid applies again.
        var outside = new ScheduleRuleSettings
        {
            Enabled = true, StartMinutes = 9 * 60, EndMinutes = 17 * 60, Plan = WellKnownPlans.PowerSaver,
        };
        var grid = RulesEngine.Resolve(
            snapshot, new IdleSettings(), new PlanRules { AcActive = WellKnownPlans.Balanced }, null,
            schedule: outside, now: At(20));
        Assert.Equal(WellKnownPlans.Balanced, grid.PlanGuid);
    }
}

public sealed class HotkeyChordTests
{
    [Fact]
    public void Default_IsCtrlAltP()
    {
        Assert.Equal(HotkeyChord.ModControl | HotkeyChord.ModAlt, HotkeyChord.Default.Modifiers);
        Assert.Equal((uint)'P', HotkeyChord.Default.VirtualKey);
        Assert.Equal("Ctrl+Alt+P", HotkeyChord.Default.ToString());
    }

    [Fact]
    public void ParsesModifiersKeysAndAliases()
    {
        Assert.True(HotkeyChord.TryParse("ctrl+alt+shift+p", out HotkeyChord? chord, out _));
        Assert.Equal(new HotkeyChord(0x0007, (uint)'P'), chord);
        Assert.Equal("Ctrl+Alt+Shift+P", chord!.ToString());

        Assert.True(HotkeyChord.TryParse("Win+F5", out chord, out _));
        Assert.Equal(new HotkeyChord(HotkeyChord.ModWin, 0x74), chord);
        Assert.Equal("Win+F5", chord!.ToString());

        Assert.True(HotkeyChord.TryParse("alt+3", out chord, out _));
        Assert.Equal((uint)'3', chord!.VirtualKey);
    }

    [Fact]
    public void RoundTripsThroughText()
    {
        foreach (string text in new[] { "Ctrl+P", "Alt+Shift+F12", "Ctrl+Win+9", "Shift+A" })
        {
            Assert.True(HotkeyChord.TryParse(text, out HotkeyChord? chord, out string? error), error);
            Assert.Equal(text, chord!.ToString());
        }
    }

    [Fact]
    public void InvalidChords_ReportWhy()
    {
        foreach (string text in new[]
        {
            "", "   ", "P", "Ctrl", "Ctrl+", "Ctrl+Alt", "Ctrl+Ctrl+P",
            "Ctrl+A+B", "Ctrl+Banana", "Ctrl+F25", "Ctrl++P",
        })
        {
            Assert.False(HotkeyChord.TryParse(text, out HotkeyChord? chord, out string? error), text);
            Assert.Null(chord);
            Assert.False(string.IsNullOrWhiteSpace(error), text);
        }
    }

    [Fact]
    public void FromConfig_Sanitises()
    {
        Assert.Equal(HotkeyChord.Default, HotkeyChord.FromConfig(0, 0));
        Assert.Equal(new HotkeyChord(HotkeyChord.ModShift, (uint)'A'),
            HotkeyChord.FromConfig(HotkeyChord.ModShift | 0x4000, (uint)'A'));
    }
}
