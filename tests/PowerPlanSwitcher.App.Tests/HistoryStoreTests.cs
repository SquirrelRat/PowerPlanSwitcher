using System.IO;
using PowerPlanSwitcher.Core;
using PowerPlanSwitcher.Platform;
using PowerPlanSwitcher.Services;

namespace PowerPlanSwitcher.App.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _directory;

    public HistoryStoreTests()
    {
        _directory = Path.Combine(
            Path.GetTempPath(),
            "pps-history-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try { Directory.Delete(_directory, recursive: true); } catch (Exception) { }
    }

    private static SwitchRecord Record(string plan, int hour) => new(
        new DateTimeOffset(2026, 12, 14, hour, 0, 0, TimeSpan.Zero),
        plan, Activity.Active, PowerSource.Ac, "user active", false);

    [Fact]
    public void SaveThenLoad_RoundTrips()
    {
        var store = new HistoryStore(_directory);
        var records = new[] { Record("Balanced", 9), Record("Power saver", 10) };

        Assert.True(store.Save(records));

        var loaded = store.Load();
        Assert.Equal(2, loaded.Count);
        Assert.Equal("Balanced", loaded[0].PlanName);
        Assert.Equal("Power saver", loaded[1].PlanName);
        Assert.Equal(Activity.Active, loaded[1].Activity);
    }

    [Fact]
    public void Load_MissingOrCorruptFile_IsEmpty()
    {
        var store = new HistoryStore(_directory);
        Assert.Empty(store.Load());

        File.WriteAllText(Path.Combine(_directory, HistoryStore.FileName), "not json");
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Load_CapsAtTwenty()
    {
        var store = new HistoryStore(_directory);
        var many = Enumerable.Range(0, 30).Select(i => Record("Plan" + i, 9)).ToArray();
        Assert.True(store.Save(many));

        var loaded = store.Load();

        Assert.Equal(20, loaded.Count);
        Assert.Equal("Plan10", loaded[0].PlanName);
        Assert.Equal("Plan29", loaded[^1].PlanName);
    }

    [Fact]
    public void AppState_RestoreAndAddHistory_RaisePersistence()
    {
        var state = new AppState
        {
            Config = AppConfig.CreateDefault(),
            Plans = Array.Empty<PowerPlanInfo>(),
        };
        state.RestoreHistory(new[] { Record("Balanced", 8) });
        Assert.Single(state.History);

        int notifications = 0;
        state.HistoryChanged += () => notifications++;
        state.AddHistory(Record("Power saver", 9));

        Assert.Equal(1, notifications);
        Assert.Equal(2, state.History.Count);
        Assert.Equal("Power saver", state.History[^1].PlanName);
    }
}
