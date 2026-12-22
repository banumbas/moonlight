using Content.IntegrationTests.Fixtures;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class SwimmingPoolContactTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    public async Task MouseTouchesBothPoolTilesAtTheirSharedEdge()
    {
        var map = await Pair.CreateTestMap();
        var left = EntityUid.Invalid;
        var right = EntityUid.Invalid;
        var mouse = EntityUid.Invalid;
        await Server.WaitPost(() =>
        {
            var grid = map.Grid;
            SEntMan.System<SharedMapSystem>().SetTile(grid, new Vector2i(1, 0), map.Tile.Tile);
            left = SEntMan.SpawnAttachedTo("MoonlightSwimmingPool", new EntityCoordinates(grid, 0.5f, 0.5f));
            right = SEntMan.SpawnAttachedTo("MoonlightSwimmingPool", new EntityCoordinates(grid, 1.5f, 0.5f));
            mouse = SEntMan.SpawnAttachedTo("MobMouse", new EntityCoordinates(grid, 1, 0.5f));
        });

        // The physics system establishes contacts on the first step after spawning.
        await Server.WaitRunTicks(1);
        await Server.WaitAssertion(() =>
        {
            var touching = SEntMan.System<SharedPhysicsSystem>().GetContactingEntities(mouse);
            Assert.That(touching, Does.Contain(left).And.Contain(right));
        });
    }
}
