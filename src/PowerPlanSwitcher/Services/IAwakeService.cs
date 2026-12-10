namespace PowerPlanSwitcher.Services;

/// <summary>Applies/releases a continuous keep-awake execution state. Never throws.</summary>
public interface IAwakeService
{
    void Apply(bool keepAwake, bool keepScreenOn);
}
