using PowerPlanSwitcher.Platform;

namespace PowerPlanSwitcher.App.Tests;

public sealed class DeploymentInfoTests
{
    [Fact]
    public void TestHost_IsTreatedAsFrameworkDependent()
    {
        // The xUnit test host is a small, runtime-dependent process, so the
        // same detection the updater uses must say "not self-contained".
        Assert.False(DeploymentInfo.IsSelfContained());
    }
}
