using Content.IntegrationTests.Fixtures;
using Content.Server.Destructible;
using Content.Shared.Damage.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics;

namespace Content.IntegrationTests.Tests._Moonlight.Vehicles;

[TestFixture]
public sealed class VehicleInteriorTest : GameTest
{
    [Test]
    public async Task SeatsAndExitHatchOnMapInit()
    {
        var map = await Pair.CreateTestMap(false);
        var maps = Server.System<SharedMapSystem>();

        await Server.WaitAssertion(() =>
        {
            var driver = SSpawnAtPosition("VehicleSeatDriver", map.GridCoords);
            var pilot = SSpawnAtPosition("VehicleSeatPilot", map.GridCoords);
            var hatch = SSpawnAtPosition("VehicleTankExitHatch", map.GridCoords);

            Assert.That(SEntMan.HasComponent<DamageableComponent>(driver), Is.True);
            Assert.That(SEntMan.HasComponent<DestructibleComponent>(driver), Is.True);

            maps.InitializeMap(map.MapId);

            Assert.That(SEntMan.HasComponent<DamageableComponent>(driver), Is.False);
            Assert.That(SEntMan.HasComponent<DestructibleComponent>(driver), Is.False);
            Assert.That(SEntMan.HasComponent<DamageableComponent>(pilot), Is.False);
            Assert.That(SEntMan.HasComponent<DestructibleComponent>(pilot), Is.True);
            Assert.That(SEntMan.HasComponent<OccluderComponent>(hatch), Is.False);
            Assert.That(SComp<FixturesComponent>(hatch).FixtureCount, Is.Zero);
        });

        await Server.WaitPost(() => maps.DeleteMap(map.MapId));
    }
}
