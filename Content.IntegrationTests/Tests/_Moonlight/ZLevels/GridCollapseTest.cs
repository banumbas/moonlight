using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.ZCollapse;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Server.GameTicking;
using Content.Shared.CCVar;
using Content.Shared.Maps;
using Robust.Shared.EntitySerialization;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class GridCollapseTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    [EnsureCVar(Side.Server, typeof(CCVars), nameof(CCVars.GridFill), false)]
    public async Task StationGridsCollapseUnsupportedConstruction()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var tiles = em.System<TileSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var timing = Server.ResolveDependency<IGameTiming>();
        var surfaceMap = EntityUid.Invalid;
        var networkUid = EntityUid.Invalid;
        Entity<MapGridComponent> cave = default;
        var natural = new Vector2i(4000, 4000);
        var grounded = natural + new Vector2i(1, 0);
        var suspended = natural + new Vector2i(2, 0);
        var stone = new Tile(definitions["MoonlightStone"].TileId);
        var lattice = new Tile(definitions["Lattice"].TileId);
        var plating = (ContentTileDefinition) definitions["Plating"];
        var steel = (ContentTileDefinition) definitions["FloorSteel"];

        try
        {
            await Server.WaitPost(() =>
            {
                var options = DeserializationOptions.Default with { InitializeMaps = true };
                ProtoId<GameMapPrototype> thalweg = "MoonlightThalweg";
                em.System<GameTicker>().LoadGameMap(Server.ProtoMan.Index(thalweg), out var mapId, options);
                surfaceMap = maps.GetMapOrInvalid(mapId);
                Assert.That(zLevels.TryGetMapNetwork(surfaceMap, out var network), Is.True);
                networkUid = network.Owner;

                for (var depth = -3; depth <= 2; depth++)
                {
                    Assert.That(zLevels.TryGetMapAtDepth((network.Owner, network.Comp), depth, out var mapUid), Is.True);
                    var grid = em.TryGetComponent<MapGridComponent>(mapUid, out var mapGrid)
                        ? new Entity<MapGridComponent>(mapUid, mapGrid)
                        : maps.GetAllGrids(em.GetComponent<MapComponent>(mapUid).MapId).MaxBy(grid => grid.Comp.ChunkCount);
                    Assert.That(em.HasComponent<MoonlightGridStabilityComponent>(grid.Owner), Is.True, $"Depth {depth}");
                    if (depth == -2)
                        cave = grid;
                }

                // One floor is built directly over solid terrain. The other sits over a lattice
                // above a cavity, with neither a support wall nor a core to keep it up.
                maps.SetTiles(cave, [(natural, stone), (grounded, stone), (suspended, lattice)]);
                Assert.That(tiles.ReplaceTile(maps.GetTileRef(cave, cave.Comp, grounded), plating), Is.True);
                Assert.That(tiles.ReplaceTile(maps.GetTileRef(cave, cave.Comp, suspended), steel), Is.True);
            });

            await Server.WaitRunTicks(8);
            await Server.WaitPost(() =>
            {
                var collapse = em.GetComponent<MoonlightGridStabilityComponent>(cave);
                Assert.That(collapse.ConstructedTiles, Does.Not.Contain(natural));
                Assert.That(collapse.Stability.GetValueOrDefault(grounded), Is.Positive);
                Assert.That(collapse.PendingCollapses.ContainsKey(grounded), Is.False);
                Assert.That(collapse.PendingCollapses.ContainsKey(suspended), Is.True);
                collapse.PendingCollapses[suspended] = timing.CurTime;
            });

            await Server.WaitRunTicks(2);
            await Server.WaitAssertion(() =>
            {
                Assert.That(maps.GetTileRef(cave, cave.Comp, natural).Tile, Is.EqualTo(stone));
                Assert.That(maps.GetTileRef(cave, cave.Comp, grounded).Tile.TypeId, Is.EqualTo(plating.TileId));
                Assert.That(maps.GetTileRef(cave, cave.Comp, suspended).Tile, Is.EqualTo(lattice),
                    "Collapse must restore the actual underlying tile from its placement history.");
            });
        }
        finally
        {
            if (networkUid.IsValid())
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(networkUid));
                await Server.WaitRunTicks(2);
            }
            else if (surfaceMap.IsValid())
            {
                await Server.WaitPost(() => em.DeleteEntity(surfaceMap));
            }
        }
    }
}
