using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.Planet;
using Content.Server._Moonlight.ZCollapse;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Server.GameTicking;
using Content.Server.Shuttles.Systems;
using Content.Shared._Moonlight.Planet;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.CCVar;
using Content.Shared.Light.Components;
using Content.Shared.Maps;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Content.Shared.Tiles;
using Robust.Shared;
using Robust.Shared.EntitySerialization;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class GridCollapseTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    [EnsureCVar(Side.Server, typeof(CVars), nameof(CVars.GridSplitting), true)]
    public async Task SplitFloorRetainsSupportBelowAndCollapsesOnlyAfterLosingIt()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var shuttles = em.System<ShuttleSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var timing = Server.ResolveDependency<IGameTiming>();
        var plating = new Tile(definitions["Plating"].TileId);
        var lattice = new Tile(definitions["Lattice"].TileId);

        var leftSupport = new Vector2i(4, 0);
        var rightSupport = new Vector2i(15, 0);
        var leftUnsupported = new Vector2i(10, 0);
        var rightUnsupported = new Vector2i(20, 0);

        var network = EntityUid.Invalid;
        var rightWall = EntityUid.Invalid;
        Entity<MapGridComponent> upper = default;
        Entity<MapGridComponent> fragment = default;
        Vector2i fragmentSupported = default;
        Vector2i fragmentUnsupported = default;

        try
        {
            await Server.WaitPost(CreateSupportedFloor);

            await Server.WaitRunTicks(8);
            await Server.WaitPost(() =>
            {
                var stability = em.GetComponent<MoonlightGridStabilityComponent>(upper);
                Assert.That(stability.Stability.GetValueOrDefault(rightSupport), Is.Positive);
                Assert.That(stability.Stability, Does.Not.ContainKey(rightUnsupported));
                Assert.That(stability.PendingCollapses, Is.Empty);

                var supportedPosition = maps.GridTileToWorld(upper, upper.Comp, rightSupport);
                var unsupportedPosition = maps.GridTileToWorld(upper, upper.Comp, rightUnsupported);
                maps.SetTile(upper, new Vector2i(11, 0), Tile.Empty);
                fragment = maps.GetAllGrids(supportedPosition.MapId).Single(grid => grid.Owner != upper.Owner);
                fragmentSupported = maps.TileIndicesFor(fragment, supportedPosition);
                fragmentUnsupported = maps.TileIndicesFor(fragment, unsupportedPosition);
                Assert.That(fragmentSupported, Is.Not.EqualTo(rightSupport));
            });

            await Server.WaitRunTicks(8);
            await Server.WaitPost(() =>
            {
                var stability = em.GetComponent<MoonlightGridStabilityComponent>(fragment);
                Assert.That(stability.Stability.GetValueOrDefault(fragmentSupported), Is.Positive);
                Assert.That(stability.PendingCollapses, Is.Empty);
                Assert.That(em.GetComponent<PhysicsComponent>(fragment).BodyType, Is.EqualTo(BodyType.Static));
                Assert.That(em.HasComponent<MoonlightZLevelRoofComponent>(fragment), Is.True);
                Assert.That(em.HasComponent<MoonlightPlanetaryGridRoofComponent>(fragment), Is.False);
                Assert.That(em.HasComponent<SunShadowCycleComponent>(fragment), Is.True);

                em.DeleteEntity(rightWall);
            });

            await Server.WaitRunTicks(8);
            await Server.WaitPost(() =>
            {
                var left = em.GetComponent<MoonlightGridStabilityComponent>(upper);
                var right = em.GetComponent<MoonlightGridStabilityComponent>(fragment);
                Assert.That(left.Stability.GetValueOrDefault(leftSupport), Is.Positive);
                Assert.That(left.PendingCollapses, Is.Empty);
                Assert.That(right.PendingCollapses, Does.ContainKey(fragmentSupported));
                Assert.That(right.PendingCollapses, Does.Not.ContainKey(fragmentUnsupported));
                right.PendingCollapses[fragmentSupported] = timing.CurTime;
            });

            await Server.WaitRunTicks(2);
            await Server.WaitAssertion(() =>
            {
                Assert.That(maps.GetTileRef(fragment, fragment.Comp, fragmentSupported).Tile, Is.EqualTo(lattice));
                Assert.That(maps.GetTileRef(fragment, fragment.Comp, fragmentUnsupported).Tile, Is.EqualTo(plating));
                Assert.That(maps.GetTileRef(upper, upper.Comp, leftUnsupported).Tile, Is.EqualTo(plating));
            });
        }
        finally
        {
            if (network.IsValid())
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }
        }

        void CreateSupportedFloor()
        {
            var baseMap = maps.CreateMap();
            var upperMap = maps.CreateMap();
            em.EnsureComponent<MoonlightPlanetMapComponent>(baseMap);

            var lower = maps.CreateGridEntity(baseMap);
            upper = maps.CreateGridEntity(upperMap);
            shuttles.Toggle(upper, em.GetComponent<ShuttleComponent>(upper));
            maps.SetTiles(lower, Enumerable.Range(0, 21).Select(x => (new Vector2i(x, 0), plating)).ToList());
            maps.SetTiles(upper, Enumerable.Range(0, 21).Select(x => (new Vector2i(x, 0), plating)).ToList());

            em.SpawnAttachedTo("WallSolid", maps.GridTileToLocal(lower, lower.Comp, leftSupport));
            rightWall = em.SpawnAttachedTo("WallSolid", maps.GridTileToLocal(lower, lower.Comp, rightSupport));
            Assert.That(em.GetComponent<TransformComponent>(rightWall).Anchored, Is.True);

            em.EnsureComponent<MoonlightZLevelRoofComponent>(upper);
            var zNetwork = zLevels.CreateMapNetwork();
            network = zNetwork;
            Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
            {
                [baseMap] = 0,
                [upperMap] = 1,
            }), Is.True);
            em.EnsureComponent<MoonlightGridStabilityComponent>(lower);
            em.EnsureComponent<MoonlightGridStabilityComponent>(upper);
        }
    }

    [Test]
    [EnsureCVar(Side.Server, typeof(CVars), nameof(CVars.GridSplitting), true)]
    public async Task StationGridsCollapseUnsupportedConstruction()
    {
        await OverrideCVar(Side.Server, CCVars.GridFill, false);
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

                for (var depth = -4; depth <= 2; depth++)
                {
                    Assert.That(zLevels.TryGetMapAtDepth((network.Owner, network.Comp), depth, out var mapUid), Is.True);
                    var levelMap = em.GetComponent<MapComponent>(mapUid);
                    AssertLevelGrids(mapUid, levelMap.MapId, depth);

                    if (depth == -4)
                        continue;

                    var grid = em.TryGetComponent<MapGridComponent>(mapUid, out var mapGrid)
                        ? new Entity<MapGridComponent>(mapUid, mapGrid)
                        : maps.GetAllGrids(levelMap.MapId).MaxBy(grid => grid.Comp.ChunkCount);
                    Assert.That(em.HasComponent<MoonlightGridStabilityComponent>(grid.Owner), Is.True, $"Depth {depth}");
                    if (depth == -2)
                        cave = grid;
                }

                AssertSurfacePreparationKeepsGrids(mapId);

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

        void AssertLevelGrids(EntityUid mapUid, MapId mapId, int depth)
        {
            foreach (var levelGrid in maps.GetAllGrids(mapId))
            {
                var terrain = levelGrid.Owner != mapUid && em.HasComponent<MoonlightBiomeStreamingComponent>(levelGrid);
                Assert.That(levelGrid.Comp.CanSplit, Is.EqualTo(!terrain), $"Depth {depth}, grid {levelGrid.Owner}");

                // The map entity itself has no separate physics body.
                if (levelGrid.Owner == mapUid)
                    continue;

                Assert.That(em.HasComponent<MoonlightFixedGridComponent>(levelGrid.Owner), Is.True, $"Depth {depth}");
                var shuttle = em.GetComponent<ShuttleComponent>(levelGrid.Owner);
                Assert.That(shuttle.Enabled, Is.False, $"Depth {depth}");
                Assert.That(em.GetComponent<PhysicsComponent>(levelGrid.Owner).BodyType, Is.EqualTo(BodyType.Static), $"Depth {depth}");
            }
        }

        void AssertSurfacePreparationKeepsGrids(MapId mapId)
        {
            var surface = maps.GetAllGrids(mapId).Single(g => em.HasComponent<MoonlightBiomeStreamingComponent>(g));
            var station = em.GetComponent<StationMemberComponent>(surface).Station;
            var data = em.GetComponent<StationDataComponent>(station);
            var originalGrids = maps.GetAllGrids(mapId).Count();
            var originalMembers = data.Grids.Count;

            foreach (var x in new[] { 160, 161, 164 })
            {
                var target = new Vector2i(x, 160);
                var prepare = new MoonlightPrepareFloorPlacementEvent(target);
                em.EventBus.RaiseLocalEvent(surface.Owner, ref prepare);
                Assert.That(maps.GetTileRef(surface, target).Tile.IsEmpty, Is.False);
            }

            Assert.That(maps.GetAllGrids(mapId).Count(), Is.EqualTo(originalGrids));
            Assert.That(data.Grids, Has.Count.EqualTo(originalMembers));
        }
    }
}
