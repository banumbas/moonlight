using System.Collections.Generic;
using System.Numerics;
using Content.Client._Moonlight.ZLevels.Core;
using Content.IntegrationTests.Fixtures;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class OpeningBoundsAggregateTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    public async Task CombinedBoundsMatchCollectedTilesAcrossTransformsAndCoverage()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var tiles = Server.ResolveDependency<ITileDefinitionManager>();
        var cache = new MoonlightZLevelOpeningCache();
        var grids = new List<Entity<MapGridComponent>>();
        var individual = new List<Box2>();
        var query = new Box2(-4, -4, 4, 4);
        EntityUid mapUid = default;
        Entity<MapGridComponent> floor = default;
        Entity<MapGridComponent> cover = default;

        void CheckBounds(Box2? expected)
        {
            var mapId = em.GetComponent<MapComponent>(mapUid).MapId;
            individual.Clear();
            var collected = cache.TryFindOpeningBounds(mapId, query, individual, out var oldBounds,
                int.MaxValue, true, grids, map, transform, tiles);
            var gridCount = grids.Count;
            var combined = cache.TryFindCombinedOpeningBounds(mapId, query, grids, map, transform, tiles,
                out var newBounds);
            Assert.Multiple(() =>
            {
                Assert.That(combined, Is.EqualTo(collected));
                Assert.That(newBounds, Is.EqualTo(oldBounds));
                Assert.That(grids, Has.Count.EqualTo(gridCount), "The prepared grid snapshot is caller-owned.");
                Assert.That(combined, Is.EqualTo(expected != null));
                if (expected != null)
                    Assert.That(newBounds, Is.EqualTo(expected.Value));
            });
        }

        try
        {
            await Server.WaitPost(() =>
            {
                mapUid = map.CreateMap();
                floor = map.CreateGridEntity(mapUid);
                floor.Comp.CanSplit = false;
                var plating = new Tile(tiles["Plating"].TileId);
                var batch = new List<(Vector2i, Tile)>();
                for (var x = -16; x < 16; x++)
                for (var y = -16; y < 16; y++)
                    batch.Add((new Vector2i(x, y), plating));
                map.SetTiles(floor, floor.Comp, batch);
                map.SetTile(floor, new Vector2i(-2, -1), Tile.Empty);
                map.SetTile(floor, new Vector2i(1, 2), Tile.Empty);
            });
            await Server.WaitAssertion(() => CheckBounds(new Box2(-2, -1, 2, 3)));

            await Server.WaitPost(() =>
                transform.SetWorldPositionRotation(floor, new Vector2(0.5f, -0.25f), Angle.FromDegrees(37)));
            await Server.WaitAssertion(() =>
            {
                var matrix = transform.GetWorldMatrix(floor);
                // Transform each opening first: transforming their local envelope instead would
                // add unoccupied corners and enlarge the crop on rotated grids.
                var expected = matrix.TransformBox(new Box2(-2, -1, -1, 0))
                    .Union(matrix.TransformBox(new Box2(1, 2, 2, 3)));
                CheckBounds(expected);
            });

            await Server.WaitPost(() =>
            {
                cover = map.CreateGridEntity(mapUid);
                cover.Comp.CanSplit = false;
                var plating = new Tile(tiles["Plating"].TileId);
                var batch = new List<(Vector2i, Tile)>();
                for (var x = -16; x < 16; x++)
                for (var y = -16; y < 16; y++)
                    batch.Add((new Vector2i(x, y), plating));
                map.SetTiles(cover, cover.Comp, batch);
            });
            await Server.WaitAssertion(() => CheckBounds(null));
            await Server.WaitPost(() => transform.SetWorldPositionRotation(cover, new Vector2(48, 0), Angle.FromDegrees(71)));
            await Server.WaitAssertion(() =>
            {
                var matrix = transform.GetWorldMatrix(floor);
                CheckBounds(matrix.TransformBox(new Box2(-2, -1, -1, 0))
                    .Union(matrix.TransformBox(new Box2(1, 2, 2, 3))));
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [Test]
    public async Task EmptyMapAndLegacyEarlyExitContractsRemainDistinct()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var tiles = Server.ResolveDependency<ITileDefinitionManager>();
        var cache = new MoonlightZLevelOpeningCache();
        var grids = new List<Entity<MapGridComponent>>();
        var individual = new List<Box2>();
        var query = new Box2(0, 0, 15, 7);
        EntityUid mapUid = default;
        Entity<MapGridComponent> floor = default;

        try
        {
            await Server.WaitPost(() => mapUid = map.CreateMap());
            await Server.WaitAssertion(() =>
            {
                var mapId = em.GetComponent<MapComponent>(mapUid).MapId;
                Assert.That(cache.TryFindOpeningBounds(mapId, query, individual, out var oldBounds,
                    int.MaxValue, true, grids, map, transform, tiles), Is.False);
                Assert.That(cache.TryFindCombinedOpeningBounds(mapId, query, grids, map, transform, tiles,
                    out var newBounds), Is.False);
                Assert.That(newBounds, Is.EqualTo(oldBounds));

                var view = new MoonlightZLevelViewOpeningCache();
                Assert.That(view.TryFindOpeningBounds(mapId, query, true, cache, map, transform, tiles,
                    out var viewBounds), Is.True, "The viewport still treats terrain-free maps as open space.");
                Assert.That(viewBounds, Is.EqualTo(query));
            });

            await Server.WaitPost(() =>
            {
                floor = map.CreateGridEntity(mapUid);
                floor.Comp.CanSplit = false;
                var plating = new Tile(tiles["Plating"].TileId);
                var batch = new List<(Vector2i, Tile)>();
                for (var x = -16; x < 32; x++)
                for (var y = -16; y < 16; y++)
                    batch.Add((new Vector2i(x, y), plating));
                map.SetTiles(floor, floor.Comp, batch);
                map.SetTile(floor, new Vector2i(-1, -1), Tile.Empty);
                map.SetTile(floor, new Vector2i(8, 0), Tile.Empty);
            });
            await Server.WaitAssertion(() =>
            {
                var mapId = em.GetComponent<MapComponent>(mapUid).MapId;
                Assert.That(cache.TryFindOpeningBounds(mapId, query, null, out var booleanBounds,
                    int.MaxValue, true, grids, map, transform, tiles), Is.True);
                Assert.That(booleanBounds, Is.EqualTo(default(Box2)));
                Assert.That(cache.GetCachedChunkCount(floor), Is.EqualTo(1),
                    "A boolean search must stop at the opening in its first chunk.");

                Assert.That(cache.TryFindOpeningBounds(mapId, query, individual, out var limitedBounds,
                    1, true, grids, map, transform, tiles), Is.True);
                Assert.That(individual, Has.Count.EqualTo(1));
                Assert.That(limitedBounds, Is.EqualTo(individual[0]));
                Assert.That(cache.TryFindCombinedOpeningBounds(mapId, query, grids, map, transform, tiles,
                    out var completeBounds), Is.True);
                Assert.That(completeBounds, Is.EqualTo(new Box2(-1, -1, 9, 1)));
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }
}
