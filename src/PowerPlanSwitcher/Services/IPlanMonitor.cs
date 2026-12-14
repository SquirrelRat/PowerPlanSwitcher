namespace PowerPlanSwitcher.Services;

/// <summary>The monitor operations the settings window needs.</summary>
public interface IPlanMonitor
{
    void RunNow();

    /// <summary>Drops cached plan/policy reads so the next pass re-reads them (e.g. after creating a plan).</summary>
    void InvalidateCaches();
}
