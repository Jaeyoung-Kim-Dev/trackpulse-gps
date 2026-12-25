using Microsoft.VisualStudio.TestTools.UnitTesting;
using TrackPulse.Api.Services;

namespace TrackPulse.Api.Tests;

[TestClass]
public class FleetStateCoordinatorTests
{
    [TestMethod]
    public void MarkManualOverride_ShouldProtectVehicleUntilWindowExpires()
    {
        var coordinator = new FleetStateCoordinator();

        Assert.IsFalse(coordinator.IsManualOverrideActive(101));

        coordinator.MarkManualOverride(101, TimeSpan.FromSeconds(5));
        Assert.IsTrue(coordinator.IsManualOverrideActive(101));
        Assert.IsFalse(coordinator.IsManualOverrideActive(102));
    }

    [TestMethod]
    public async Task MarkManualOverride_ShouldExpireAfterDuration()
    {
        var coordinator = new FleetStateCoordinator();

        coordinator.MarkManualOverride(7, TimeSpan.FromMilliseconds(40));
        Assert.IsTrue(coordinator.IsManualOverrideActive(7));

        await Task.Delay(80);
        Assert.IsFalse(coordinator.IsManualOverrideActive(7));
    }
}