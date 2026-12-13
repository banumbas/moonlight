using System.Collections.Generic;
using System.Numerics;
using Content.Client._Moonlight.ZLevels.Core;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Server.GameTicking;
using Content.Server.Parallax;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.CCVar;
using Content.Shared.Chasm;
using Content.Shared.Maps;
using Content.Shared.Parallax;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.EntitySerialization;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class ZLevelMovementTest : GameTest
{
    private readonly ProtoId<BiomeTemplatePrototype> _terrainTemplate = "TestMoonlightZGround";

    public override PoolSettings PoolSettings => PsDisconnected;

    private static PoolSettings ConnectedClient => new() { Connected = true };

    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          id: TestMoonlightZBody
          components:
          - type: Physics
            bodyType: Dynamic
          - type: Fixtures
            fixtures:
              body:
                shape: !type:PhysShapeCircle
                  radius: 0.2
                density: 1
                layer: [SmallMobLayer]
                mask: [SmallMobMask]
          - type: MoonlightZPhysics

        - type: biomeTemplate
          id: TestMoonlightZGround
          layers:
          - !type:BiomeTileLayer
            threshold: -1.0
            tile: MoonlightDirt
        """;

    [Test]
    [EnsureCVar(Side.Server, typeof(CCVars), nameof(CCVars.GridFill), false)]
    public async Task ThalwegMagmaFissureFallsThroughEmptyFourthLevel()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var biomes = em.System<BiomeSystem>();
        var surfaceMap = EntityUid.Invalid;
        var networkUid = EntityUid.Invalid;
        var emptyMap = EntityUid.Invalid;
        var body = EntityUid.Invalid;

        try
        {
            await Server.WaitPost(() =>
            {
                ProtoId<GameMapPrototype> thalweg = "MoonlightThalweg";
                var options = DeserializationOptions.Default with { InitializeMaps = true };
                em.System<GameTicker>().LoadGameMap(Server.ProtoMan.Index(thalweg), out var mapId, options);
                surfaceMap = maps.GetMapOrInvalid(mapId);
                Assert.That(zLevels.TryGetMapNetwork(surfaceMap, out var network), Is.True);
                networkUid = network.Owner;
                Assert.That(zLevels.TryGetMapAtDepth((network.Owner, network.Comp), -3, out var magmaMap), Is.True);
                Assert.That(zLevels.TryGetMapAtDepth((network.Owner, network.Comp), -4, out emptyMap), Is.True);
                Assert.That(zLevels.TryMapDown(emptyMap, out _), Is.False);
                Assert.That(em.GetComponent<MapGridComponent>(emptyMap).ChunkCount, Is.Zero);
                Assert.That(em.HasComponent<BiomeComponent>(emptyMap), Is.False);
                Assert.That(em.GetComponent<ParallaxComponent>(emptyMap).Parallax, Is.EqualTo("MoonlightMagma"));

                var magmaGrid = em.GetComponent<MapGridComponent>(magmaMap);
                var magmaBiome = em.GetComponent<BiomeComponent>(magmaMap);
                const int seed = 42;
                biomes.SetSeed(magmaMap, magmaBiome, seed);
                Vector2i? fissure = null;
                for (var x = 160; x < 288 && fissure == null; x++)
                for (var y = 160; y < 288 && fissure == null; y++)
                {
                    var cell = new Vector2i(x, y);
                    if (biomes.TryGetTile(cell, magmaBiome.Layers, seed, (Entity<MapGridComponent>?) null, out var tile) &&
                        tile.Value.IsEmpty)
                        fissure = cell;
                }

                Assert.That(fissure.HasValue, Is.True);
                body = em.SpawnAttachedTo("TestMoonlightZBody", maps.GridTileToLocal(magmaMap, magmaGrid, fissure!.Value));
                zLevels.RefreshGroundAfterTeleport(body);
                zLevels.SetZVelocity(body, -1f);
            });

            await Server.WaitRunTicks(5);
            await Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(emptyMap));
                Assert.That(em.GetComponent<MoonlightZPhysicsComponent>(body).LocalPosition, Is.Positive);
                Assert.That(em.HasComponent<ChasmFallingComponent>(body), Is.False,
                    "The body must first cross the fourth level before reaching the terminal chasm.");
            });

            await Server.WaitRunTicks(55);
            await Server.WaitAssertion(() => Assert.That(em.HasComponent<ChasmFallingComponent>(body), Is.True));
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

    [Test]
    public async Task OpeningCacheEvictsLeastRecentlyUsedChunks()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var tiles = Server.ResolveDependency<ITileDefinitionManager>();
        var cache = new MoonlightZLevelOpeningCache(maxCachedChunksPerGrid: 2, maxCachedChunksTotal: 3);
        EntityUid mapUid = default;

        try
        {
            await Server.WaitPost(() =>
            {
                mapUid = map.CreateMap();
                var grid = map.CreateGridEntity(mapUid);
                grid.Comp.CanSplit = false;
                var first = Vector2i.Zero;
                var second = new Vector2i(1, 0);
                var third = new Vector2i(2, 0);
                var fourth = new Vector2i(3, 0);
                var fifth = new Vector2i(4, 0);
                var sixth = new Vector2i(5, 0);
                var seventh = new Vector2i(6, 0);

                cache.ChunkHasOpening(grid, first, map, tiles);
                cache.ChunkHasOpening(grid, second, map, tiles);
                cache.ChunkHasOpening(grid, first, map, tiles);
                cache.ChunkHasOpening(grid, third, map, tiles);

                Assert.Multiple(() =>
                {
                    Assert.That(cache.GetCachedChunkCount(grid), Is.EqualTo(2));
                    Assert.That(cache.IsChunkCached(grid, first), Is.True);
                    Assert.That(cache.IsChunkCached(grid, second), Is.False);
                    Assert.That(cache.IsChunkCached(grid, third), Is.True);
                });

                var changed = new Vector2i(1, 1);
                var plating = new Tile(tiles["Plating"].TileId);
                map.SetTile(grid, changed, plating);
                cache.InvalidateTiles(grid,
                    [new TileChangedEntry(plating, Tile.Empty, Vector2i.Zero, changed)]);

                Assert.Multiple(() =>
                {
                    Assert.That(cache.GetCachedChunkCount(grid), Is.EqualTo(1));
                    Assert.That(cache.GetCachedChunkCount(), Is.EqualTo(1));
                    Assert.That(cache.IsChunkCached(grid, first), Is.False);
                    Assert.That(cache.IsChunkCached(grid, third), Is.True);
                });

                cache.ChunkHasOpening(grid, second, map, tiles);
                cache.ChunkHasOpening(grid, fourth, map, tiles);
                Assert.Multiple(() =>
                {
                    Assert.That(cache.GetCachedChunkCount(grid), Is.EqualTo(2));
                    Assert.That(cache.GetCachedChunkCount(), Is.EqualTo(2));
                    Assert.That(cache.IsChunkCached(grid, third), Is.False);
                    Assert.That(cache.IsChunkCached(grid, second), Is.True);
                    Assert.That(cache.IsChunkCached(grid, fourth), Is.True);
                });

                cache.InvalidateTiles(grid, ReadOnlySpan<TileChangedEntry>.Empty);
                Assert.That(cache.GetCachedChunkCount(grid), Is.Zero);
                Assert.That(cache.GetCachedChunkCount(), Is.Zero);
                cache.ChunkHasOpening(grid, fifth, map, tiles);
                cache.ChunkHasOpening(grid, sixth, map, tiles);
                cache.ChunkHasOpening(grid, seventh, map, tiles);
                Assert.Multiple(() =>
                {
                    Assert.That(cache.GetCachedChunkCount(grid), Is.EqualTo(2));
                    Assert.That(cache.GetCachedChunkCount(), Is.EqualTo(2));
                    Assert.That(cache.IsChunkCached(grid, fifth), Is.False);
                    Assert.That(cache.IsChunkCached(grid, sixth), Is.True);
                    Assert.That(cache.IsChunkCached(grid, seventh), Is.True);
                });

                var otherGrid = map.CreateGridEntity(mapUid);
                otherGrid.Comp.CanSplit = false;
                var otherFirst = new Vector2i(10, 0);
                var otherSecond = new Vector2i(11, 0);
                cache.ChunkHasOpening(otherGrid, otherFirst, map, tiles);
                cache.ChunkHasOpening(grid, sixth, map, tiles);
                cache.ChunkHasOpening(otherGrid, otherSecond, map, tiles);
                Assert.Multiple(() =>
                {
                    Assert.That(cache.GetCachedChunkCount(), Is.EqualTo(3));
                    Assert.That(cache.GetCachedChunkCount(grid), Is.EqualTo(1));
                    Assert.That(cache.GetCachedChunkCount(otherGrid), Is.EqualTo(2));
                    Assert.That(cache.IsChunkCached(grid, sixth), Is.True);
                    Assert.That(cache.IsChunkCached(grid, seventh), Is.False);
                    Assert.That(cache.IsChunkCached(otherGrid, otherFirst), Is.True);
                    Assert.That(cache.IsChunkCached(otherGrid, otherSecond), Is.True);
                });

                cache.RemoveGrid(grid);
                Assert.That(cache.GetCachedChunkCount(grid), Is.Zero);
                Assert.That(cache.GetCachedChunkCount(), Is.EqualTo(2));
                cache.RemoveGrid(otherGrid);
                Assert.That(cache.GetCachedChunkCount(otherGrid), Is.Zero);
                Assert.That(cache.GetCachedChunkCount(), Is.Zero);
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task SparseTileEditsPreserveSleepingBodiesAndRemovedFloorStillFalls(bool wallBelow)
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var tiles = Server.ResolveDependency<ITileDefinitionManager>();
        EntityUid network = default;
        EntityUid lowerMap = default;
        Entity<MapGridComponent> upper = default;
        EntityUid body = default;
        EntityUid wall = default;

        try
        {
            await Server.WaitPost(() =>
            {
                var upperMap = map.CreateMap();
                lowerMap = map.CreateMap();
                upper = map.CreateGridEntity(upperMap);
                var lower = map.CreateGridEntity(lowerMap);
                upper.Comp.CanSplit = false;
                lower.Comp.CanSplit = false;
                var plating = new Tile(tiles["Plating"].TileId);
                map.SetTile(upper, Vector2i.Zero, plating);
                map.SetTile(lower, Vector2i.Zero, plating);
                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [upperMap] = 0,
                    [lowerMap] = -1,
                });
                if (wallBelow)
                    wall = em.SpawnEntity("WallSolid", map.GridTileToLocal(lower, lower.Comp, Vector2i.Zero));
                body = em.SpawnEntity("TestMoonlightZBody", map.GridTileToLocal(upper, upper.Comp, Vector2i.Zero));
            });

            await Server.WaitRunTicks(3);
            await Server.WaitPost(() =>
            {
                zLevels.SleepBody(body);
                map.SetTile(upper, Vector2i.Zero, new Tile(tiles["MoonlightStone"].TileId));
                var plating = new Tile(tiles["Plating"].TileId);
                map.SetTiles(upper, upper.Comp, new List<(Vector2i, Tile)>
                {
                    (new Vector2i(-64, 0), plating),
                    (new Vector2i(64, 0), plating),
                });
            });
            await Server.WaitRunTicks(3);
            await Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<MoonlightZPhysicsComponent>(body).Sleeping, Is.True,
                    "Distant edits in one batch must not wake bodies between those edits.");
                Assert.That(zLevels.ActiveBodies, Does.Not.Contain(body));
            });

            await Server.WaitPost(() => map.SetTile(upper, Vector2i.Zero, Tile.Empty));
            await Server.WaitRunTicks(6);
            if (wallBelow)
            {
                await Server.WaitAssertion(() =>
                {
                    Assert.That(em.GetComponent<TransformComponent>(body).MapUid,
                        Is.EqualTo(em.GetComponent<TransformComponent>(upper).MapUid),
                        "A wall below must support the body after the upper floor is removed.");
                });
                await Server.WaitPost(() =>
                {
                    zLevels.SleepBody(body);
                    em.DeleteEntity(wall);
                });
                await Server.WaitRunTicks(6);
            }
            await Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(lowerMap),
                    "Removing the floor must wake a sleeping body and let it fall to the lower map.");
                Assert.That(zLevels.ActiveBodies, Has.Exactly(1).EqualTo(body));
            });
        }
        finally
        {
            if (network != EntityUid.Invalid)
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task UnloadedBiomeFloorSupportsBodiesButRemovedFloorDoesNot(bool separateTerrainGrid)
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var biomes = em.System<BiomeSystem>();
        var template = Server.ResolveDependency<IPrototypeManager>().Index(_terrainTemplate);
        var floor = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["MoonlightDirt"].TileId);
        var target = new Vector2i(48, -24);
        EntityUid network = default;
        EntityUid body = default;
        EntityUid upperMap = default;
        EntityUid lowerMap = default;
        Entity<MapGridComponent> upper = default;
        Entity<MapGridComponent> lower = default;

        try
        {
            await Server.WaitPost(() =>
            {
                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                upperMap = map.CreateMap();
                lowerMap = map.CreateMap();
                upper = CreateTerrain(upperMap);
                lower = CreateTerrain(lowerMap);
                Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [upperMap] = 0,
                    [lowerMap] = -1,
                }), Is.True);
                body = em.SpawnEntity("TestMoonlightZBody", map.GridTileToLocal(upper, upper.Comp, Vector2i.Zero));
                transform.SetWorldPosition(body, map.GridTileToWorld(upper, upper.Comp, target).Position);
            });

            await Server.WaitRunTicks(6);
            await Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(upperMap));
                Assert.That(em.GetComponent<MoonlightZPhysicsComponent>(body).LocalPosition, Is.Zero);
                Assert.That(map.GetTileRef(upper, upper.Comp, target).Tile.IsEmpty, Is.True);
            });

            await Server.WaitPost(() =>
            {
                map.SetTile(upper, target, floor);
                map.SetTile(upper, target, Tile.Empty);
            });

            await Server.WaitRunTicks(60);
            await Server.WaitAssertion(() =>
            {
                Assert.That(em.GetComponent<TransformComponent>(body).MapUid, Is.EqualTo(lowerMap));
                Assert.That(em.GetComponent<MoonlightZPhysicsComponent>(body).LocalPosition, Is.Zero);
                Assert.That(map.GetTileRef(lower, lower.Comp, target).Tile.IsEmpty, Is.True);
            });

            if (separateTerrainGrid)
            {
                await Server.WaitPost(() =>
                {
                    transform.SetParent(lower, upperMap);
                    zLevels.RefreshGroundAfterTeleport(body);
                });
                await Server.WaitAssertion(() => Assert.That(zLevels.DistanceToGround(body), Is.EqualTo(1f)));

                await Server.WaitPost(() =>
                {
                    transform.SetParent(lower, lowerMap);
                    zLevels.RefreshGroundAfterTeleport(body);
                });
                await Server.WaitAssertion(() => Assert.That(zLevels.DistanceToGround(body), Is.Zero));
            }
        }
        finally
        {
            if (network != EntityUid.Invalid)
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }
        }

        Entity<MapGridComponent> CreateTerrain(EntityUid mapUid)
        {
            Entity<MapGridComponent> grid;
            if (separateTerrainGrid)
            {
                grid = map.CreateGridEntity(mapUid);
                var biome = em.EnsureComponent<BiomeComponent>(grid);
                biomes.SetSeed(grid, biome, 42, false);
                biomes.SetTemplate(grid, biome, template);
            }
            else
            {
                biomes.EnsurePlanet(mapUid, template, 42);
                grid = (mapUid, em.GetComponent<MapGridComponent>(mapUid));
            }

            grid.Comp.CanSplit = false;
            map.SetTile(grid, Vector2i.Zero, floor);
            return grid;
        }
    }

    [Test]
    [PairConfig(nameof(ConnectedClient))]
    public async Task ClientViewportOpeningCacheReusesSearchAndTracksTilesAndMovingFloors()
    {
        var em = Client.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var openings = em.System<MoonlightClientZLevelsSystem>().OpeningCache;
        var tiles = Client.ResolveDependency<ITileDefinitionManager>();
        var view = new MoonlightZLevelViewOpeningCache();
        EntityUid mapUid = default;
        try
        {
            await Client.WaitPost(() =>
            {
                mapUid = map.CreateMap();
                var mapId = em.GetComponent<MapComponent>(mapUid).MapId;
                var floor = map.CreateGridEntity(mapUid);
                floor.Comp.CanSplit = false;
                var plating = new Tile(tiles["Plating"].TileId);
                var batch = new List<(Vector2i, Tile)>();
                for (var x = -8; x < 8; x++)
                for (var y = -8; y < 8; y++)
                    batch.Add((new Vector2i(x, y), plating));
                map.SetTiles(floor, floor.Comp, batch);

                bool Search(Box2 bounds) => view.TryFindOpeningBounds(mapId, bounds, true,
                    openings, map, transform, tiles, out _);

                var bounds = new Box2(-0.8f, -0.8f, 0.8f, 0.8f);
                Assert.That(Search(bounds), Is.False);
                for (var frame = 0; frame < 120; frame++)
                    Assert.That(Search(bounds.Translated(new Vector2(frame / 1000f))), Is.False);
                Assert.That(view.Searches, Is.EqualTo(1), "Sub-tile camera movement must reuse the terrain search.");

                map.SetTile(floor, Vector2i.Zero, Tile.Empty);
                Assert.That(Search(bounds), Is.True);
                Assert.That(view.Searches, Is.EqualTo(2));
                map.SetTile(floor, Vector2i.Zero, plating);
                Assert.That(Search(bounds), Is.False, "A second write in the same tick must invalidate the view.");
                map.SetTile(floor, Vector2i.Zero, Tile.Empty);
                Assert.That(Search(bounds), Is.True);

                var cover = map.CreateGridEntity(mapUid);
                cover.Comp.CanSplit = false;
                map.SetTiles(cover, cover.Comp, batch);
                Assert.That(Search(bounds), Is.False, "An overlapping opaque floor must hide the opening.");
                transform.SetWorldPosition(cover, new Vector2(0.25f, 0));
                Assert.That(Search(bounds), Is.False);
                Assert.That(view.Searches, Is.EqualTo(6), "Grid movement must invalidate a cached coverage decision.");
                transform.SetWorldPosition(cover, new Vector2(32, 0));
                Assert.That(Search(bounds), Is.True);
                em.DeleteEntity(cover);
                map.SetTile(floor, Vector2i.Zero, plating);
                Assert.That(Search(bounds), Is.False);
                em.DeleteEntity(floor);
                Assert.That(Search(bounds), Is.True, "Removing the final grid leaves open space.");
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Client.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [Test]
    [PairConfig(nameof(ConnectedClient))]
    public async Task ClientOpeningBoundsIncludeAllHolesAndShrinkAfterClosingOne()
    {
        var em = Client.EntMan;
        var map = em.System<SharedMapSystem>();
        var cache = em.System<MoonlightClientZLevelsSystem>().OpeningCache;
        var tiles = Client.ResolveDependency<ITileDefinitionManager>();
        EntityUid mapUid = default;
        try
        {
            await Client.WaitAssertion(() =>
            {
                mapUid = map.CreateMap();
                var grid = map.CreateGridEntity(mapUid);
                grid.Comp.CanSplit = false;
                var plating = new Tile(tiles["Plating"].TileId);
                var batch = new List<(Vector2i, Tile)>();
                for (var x = -16; x < 16; x++)
                for (var y = -16; y < 16; y++)
                    batch.Add((new Vector2i(x, y), plating));
                map.SetTiles(grid, grid.Comp, batch);
                var start = new Vector2i(-16, -16);
                var end = new Vector2i(15, 15);
                Assert.That(cache.TryGetOpeningBounds(grid, start, end, map, tiles, out _), Is.False);

                var first = new Vector2i(-10, 4);
                var second = new Vector2i(12, -8);
                map.SetTile(grid, first, Tile.Empty);
                map.SetTile(grid, second, Tile.Empty);
                Assert.That(cache.TryGetOpeningBounds(grid, start, end, map, tiles, out var bounds), Is.True);
                Assert.That(bounds, Is.EqualTo(new Box2(-10, -8, 13, 5)));

                map.SetTile(grid, first, plating);
                Assert.That(cache.TryGetOpeningBounds(grid, end, start, map, tiles, out bounds), Is.True);
                Assert.That(bounds, Is.EqualTo(new Box2(12, -8, 13, -7)));
                map.SetTile(grid, second, plating);
                Assert.That(cache.TryGetOpeningBounds(grid, start, end, map, tiles, out _), Is.False);
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Client.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [Test]
    [PairConfig(nameof(ConnectedClient))]
    public async Task ClientOpeningCacheTracksMultipleTileChangesInOneTick()
    {
        var em = Client.EntMan;
        var map = em.System<SharedMapSystem>();
        var cache = em.System<MoonlightClientZLevelsSystem>().OpeningCache;
        var tiles = Client.ResolveDependency<ITileDefinitionManager>();
        EntityUid mapUid = default;
        var before = true;
        var removed = false;
        var replaced = true;
        ulong initialRevision = 0;
        ulong openedRevision = 0;
        ulong closedRevision = 0;

        try
        {
            await Client.WaitPost(() =>
            {
                mapUid = map.CreateMap();
                var grid = map.CreateGridEntity(mapUid);
                grid.Comp.CanSplit = false;
                var index = new Vector2i(-1, -1);
                var plating = new Tile(tiles["Plating"].TileId);
                map.SetTile(grid, index, plating);
                initialRevision = cache.GetRevision(grid);
                before = cache.HasOpeningInTileBounds(grid, index, index, map, tiles);
                map.SetTile(grid, index, Tile.Empty);
                openedRevision = cache.GetRevision(grid);
                removed = cache.HasOpeningInTileBounds(grid, index, index, map, tiles);
                map.SetTile(grid, index, plating);
                closedRevision = cache.GetRevision(grid);
                replaced = cache.HasOpeningInTileBounds(grid, index, index, map, tiles);
            });
            Assert.Multiple(() =>
            {
                Assert.That(before, Is.False);
                Assert.That(removed, Is.True, "Opening a floor must invalidate the cached render decision immediately.");
                Assert.That(replaced, Is.False, "Closing the opening in the same tick must invalidate it again.");
                Assert.That(openedRevision, Is.GreaterThan(initialRevision),
                    "An opening snapshot must notice the first write even when the simulation tick is unchanged.");
                Assert.That(closedRevision, Is.GreaterThan(openedRevision),
                    "Every forwarded tile event needs a distinct revision, not one revision per tick.");
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Client.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [Test]
    [PairConfig(nameof(ConnectedClient))]
    public async Task ClientOpeningSearchIncludesAllCornersOfRotatedWorldBounds()
    {
        var em = Client.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var cache = em.System<MoonlightClientZLevelsSystem>().OpeningCache;
        var tiles = Client.ResolveDependency<ITileDefinitionManager>();
        EntityUid mapUid = default;

        try
        {
            await Client.WaitAssertion(() =>
            {
                mapUid = map.CreateMap();
                var grid = map.CreateGridEntity(mapUid);
                grid.Comp.CanSplit = false;
                transform.SetWorldPositionRotation(grid, Vector2.Zero, Angle.FromDegrees(45));

                // Keep the whole transformed query opaque except for a tile intersecting the
                // bottom-right corner. Transforming only the world AABB's bottom-left and
                // top-right points maps both onto local Y=0 and used to omit this opening.
                var plating = new Tile(tiles["Plating"].TileId);
                var batch = new List<(Vector2i, Tile)>();
                for (var x = -4; x <= 4; x++)
                for (var y = -4; y <= 4; y++)
                    batch.Add((new Vector2i(x, y), plating));
                map.SetTiles(grid, grid.Comp, batch);
                map.SetTile(grid, new Vector2i(0, -2), Tile.Empty);

                var individualBounds = new List<Box2>();
                var grids = new List<Entity<MapGridComponent>>();
                var found = cache.TryFindOpeningBounds(
                    em.GetComponent<MapComponent>(mapUid).MapId,
                    new Box2(-1f, -1f, 1f, 1f),
                    individualBounds,
                    out _,
                    64,
                    true,
                    grids,
                    map,
                    transform,
                    tiles);

                Assert.That(found, Is.True,
                    "A rotated grid opening intersecting either off-diagonal world corner must remain searchable.");
                Assert.That(individualBounds, Has.Count.EqualTo(1));
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Client.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }
}
