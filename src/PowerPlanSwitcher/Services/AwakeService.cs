using System.Runtime.InteropServices;

namespace PowerPlanSwitcher.Services;

/// <summary>
/// Wraps SetThreadExecutionState. Must be called on the thread that holds the
/// state (the monitor's UI thread); called every pass, idempotently.
/// </summary>
public sealed class AwakeService : IAwakeService
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint SetThreadExecutionState(uint executionState);

    public void Apply(bool keepAwake, bool keepScreenOn)
    {
        try
        {
            uint flags = EsContinuous;
            if (keepAwake)
            {
                flags |= EsSystemRequired;
                if (keepScreenOn)
                {
                    flags |= EsDisplayRequired;
                }
            }

            SetThreadExecutionState(flags);
        }
        catch (Exception)
        {
            // Keep-awake is best-effort; a failure must never break the loop.
        }
    }
}
