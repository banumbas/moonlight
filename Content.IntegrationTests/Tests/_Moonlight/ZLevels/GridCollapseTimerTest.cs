using System;
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.ZCollapse;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.Planet;
using Content.Shared._Moonlight.ZCollapse.Events;
using Content.Shared.Maps;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class GridCollapseTimerTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    [EnsureCVar(Side.Server, typeof(CVars), nameof(CVars.GridSplitting), true)]
    public async Task ExpiringBridgeSplitsGridAndPreservesProtectedTiles()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var collapse = em.System<MoonlightZCollapseSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var plating = new Tile(definitions["Plating"].TileId);
        var lattice = new Tile(definitions["Lattice"].TileId);
        var steel = new Tile(definitions["FloorSteel"].TileId);
        var left = new Vector2i(1, 0);
        var bridge = new Vector2i(2, 0);
        var right = new Vector2i(3, 0);
        var planet = EntityUid.Invalid;
        Entity<MapGridComponent> grid = default;

        try
        {
            await Server.WaitPost(() =>
            {
                planet = maps.CreateMap();
                em.EnsureComponent<MoonlightPlanetMapComponent>(planet);
                grid = maps.CreateGridEntity(planet);
                maps.SetTiles(grid, Enumerable.Range(0, 5).Select(x => (new Vector2i(x, 0), plating)).ToList());
                em.EnsureComponent<MoonlightGridStabilityComponent>(grid);
                maps.SetTiles(grid, [(bridge, lattice), (left, steel), (right, steel)]);
            });

            await Server.WaitRunTicks(2);
            await Server.WaitAssertion(() =>
            {
                var stability = em.GetComponent<MoonlightGridStabilityComponent>(grid);
                Assert.That(stability.PendingCollapses.Keys, Is.EquivalentTo(new[] { left, bridge, right }));
                var overlay = collapse.BuildOverlayTiles(grid.Owner, grid.Comp, stability.Stability);
                Assert.That(overlay[bridge], Is.Zero);
                Assert.That(overlay[Vector2i.Zero], Is.EqualTo(MoonlightZCollapseOverlaySnapshotEvent.ProtectedMapTile));
            });

            await Server.WaitPost(() =>
            {
                // Force the bridge to collapse first, then expire both of its neighbours.
                var timers = em.GetComponent<MoonlightGridStabilityComponent>(grid).PendingCollapses;
                timers.Clear();
                timers[bridge] = TimeSpan.Zero;
                timers[left] = TimeSpan.Zero;
                timers[right] = TimeSpan.Zero;
            });
            await Server.WaitRunTicks(1);
            await Server.WaitAssertion(() =>
            {
                var grids = maps.GetAllGrids(em.GetComponent<MapComponent>(planet).MapId).ToArray();
                Assert.That(grids, Has.Length.EqualTo(2));
                foreach (var fragment in grids)
                {
                    var stability = em.GetComponent<MoonlightGridStabilityComponent>(fragment);
                    var original = stability.UnsupportedMapTiles.Single();
                    var deferred = stability.PendingCollapses.Single();
                    Assert.That(deferred.Value, Is.EqualTo(TimeSpan.Zero));
                    Assert.That(maps.GetTileRef(fragment, original).Tile, Is.EqualTo(plating));
                    Assert.That(maps.GetTileRef(fragment, deferred.Key).Tile, Is.EqualTo(steel));
                }
            });

            await Server.WaitRunTicks(2);
            await Server.WaitAssertion(() =>
            {
                foreach (var fragment in maps.GetAllGrids(em.GetComponent<MapComponent>(planet).MapId))
                {
                    var tiles = maps.GetAllTiles(fragment.Owner, fragment.Comp).Select(t => t.Tile).ToArray();
                    Assert.That(tiles, Is.EquivalentTo(new[] { plating, plating }));
                }
            });
        }
        finally
        {
            if (planet.IsValid())
                await Server.WaitPost(() => em.DeleteEntity(planet));
        }
    }

    [Test]
    public async Task UnknownLayerPreventsCollapseAndPreservesAnchoredContents()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var steel = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["FloorSteel"].TileId);
        var map = await Pair.CreateTestMap(initialized: true, "Plating");
        var cell = Vector2i.Zero;
        var wall = EntityUid.Invalid;
        await Server.WaitPost(() =>
        {
            em.EnsureComponent<MoonlightGridStabilityComponent>(map.Grid);
            maps.SetTile(map.Grid, cell, steel);
            wall = em.SpawnAttachedTo("WallSolid", maps.GridTileToLocal(map.Grid, map.Grid.Comp, cell));
            var history = em.GetComponent<TileHistoryComponent>(map.Grid);
            var chunk = history.ChunkHistory[cell] = new TileHistoryChunk();
            chunk.History[cell] = ["UnknownTileWithoutAlias"];
        });

        await Server.WaitRunTicks(2);
        await Server.WaitAssertion(() =>
        {
            var stability = em.GetComponent<MoonlightGridStabilityComponent>(map.Grid);
            Assert.That(stability.PendingCollapses, Does.ContainKey(cell));
        });
        await Server.WaitPost(() =>
        {
            em.GetComponent<MoonlightGridStabilityComponent>(map.Grid).PendingCollapses[cell] = TimeSpan.Zero;
        });
        await Server.WaitRunTicks(2);
        await Server.WaitAssertion(() =>
        {
            Assert.That(maps.GetTileRef(map.Grid, cell).Tile, Is.EqualTo(steel));
            Assert.That(em.GetComponent<TransformComponent>(wall).Anchored, Is.True);
            var history = em.GetComponent<TileHistoryComponent>(map.Grid);
            Assert.That(history.ChunkHistory[cell].History[cell].Single().Id, Is.EqualTo("UnknownTileWithoutAlias"));
        });
    }

    [Test]
    public async Task ContinuousEditsAllowCollapseAndRespectNewSupport()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var collapse = em.System<MoonlightZCollapseSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var plating = new Tile(definitions["Plating"].TileId);
        var lattice = new Tile(definitions["Lattice"].TileId);
        var steel = new Tile(definitions["FloorSteel"].TileId);
        var repaired = Vector2i.Zero;
        var edited = new Vector2i(5, 0);
        var unsupported = new Vector2i(10, 0);
        var network = EntityUid.Invalid;
        Entity<MapGridComponent> lower = default;
        Entity<MapGridComponent> upper = default;

        try
        {
            await Server.WaitPost(() =>
            {
                var surface = maps.CreateMap();
                var sky = maps.CreateMap();
                var levels = zLevels.CreateMapNetwork();
                network = levels.Owner;
                zLevels.TryAddMapsIntoNetwork(levels, new Dictionary<EntityUid, int> { [surface] = 0, [sky] = 1 });
                lower = maps.CreateGridEntity(surface);
                upper = maps.CreateGridEntity(sky);
                maps.SetTile(lower, repaired, plating);
                maps.SetTiles(upper, Enumerable.Range(0, 11).Select(x => (new Vector2i(x, 0), plating)).ToList());
                em.EnsureComponent<MoonlightGridStabilityComponent>(lower);
                em.EnsureComponent<MoonlightGridStabilityComponent>(upper);
                maps.SetTiles(upper, [(repaired, steel), (unsupported, steel)]);
            });

            await Server.WaitRunTicks(2);
            await Server.WaitAssertion(() =>
            {
                var timers = em.GetComponent<MoonlightGridStabilityComponent>(upper).PendingCollapses;
                Assert.That(timers.Keys, Is.EquivalentTo(new[] { repaired, unsupported }));
            });

            // Invalidate each captured graph before it can finish, independent of CPU speed.
            // Add a wall below one end only after the final stale snapshot has been taken.
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Server.WaitPost(() =>
                {
                    var timers = em.GetComponent<MoonlightGridStabilityComponent>(upper).PendingCollapses;
                    if (attempt == 0)
                        timers[unsupported] = TimeSpan.Zero;

                    maps.SetTile(upper, edited, lattice);
                    collapse.StartPendingJobs();
                    maps.SetTile(upper, edited, plating);
                    if (attempt == 2)
                    {
                        em.SpawnAttachedTo("WallSolid", maps.GridTileToLocal(lower, lower.Comp, repaired));
                        timers[repaired] = TimeSpan.Zero;
                    }
                });
                await Server.WaitRunTicks(1);
            }

            await Server.WaitAssertion(() =>
            {
                var stability = em.GetComponent<MoonlightGridStabilityComponent>(upper);
                Assert.That(stability.Stability.GetValueOrDefault(repaired), Is.Positive);
                Assert.That(stability.PendingCollapses, Does.Not.ContainKey(repaired));
                Assert.That(maps.GetTileRef(upper, repaired).Tile, Is.EqualTo(steel));
                Assert.That(maps.GetTileRef(upper, unsupported).Tile, Is.EqualTo(plating));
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
    }
}
