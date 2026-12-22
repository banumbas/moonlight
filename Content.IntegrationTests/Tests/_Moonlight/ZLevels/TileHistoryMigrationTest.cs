using System.Collections.Generic;
using System.IO;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.Server._Moonlight.ZCollapse;
using Content.Server.Explosion.EntitySystems;
using Content.Shared.Explosion;
using Content.Shared.Maps;
using Content.Shared.Tiles;
using Robust.Shared.EntitySerialization;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class TileHistoryMigrationTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    public async Task LoadedLayersMigrateBeforeSupportChecksAndRestoreInOrder()
    {
        var maps = SEntMan.System<SharedMapSystem>();
        var loader = SEntMan.System<MapLoaderSystem>();
        var tiles = SEntMan.System<TileSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var cell = Vector2i.Zero;
        var source = await Pair.CreateTestMap(initialized: true, "FloorDark");
        var restored = EntityUid.Invalid;
        Entity<MapGridComponent> grid = default;
        var firstRemoved = false;
        var secondRemoved = false;
        try
        {
            await Server.WaitPost(() =>
            {
                // Simulate a save with old floor IDs, including each retired stone pattern.
                var history = SEntMan.GetComponent<TileHistoryComponent>(source.Grid);
                var chunk = history.ChunkHistory[cell] = new TileHistoryChunk();
                chunk.History[cell] = ["MoonlightStonebricks", "MoonlightFloor"];
                string[] patterns =
                [
                    "MoonlightStonebricksSnowed", "MoonlightStonebricksSmallCarved1",
                    "MoonlightStonebricksSmallCarved2", "MoonlightStoneLongBricks",
                    "MoonlightStoneMediumBricks", "MoonlightStoneDiamond", "MoonlightStoneSquarePattern",
                    "MoonlightStoneMediumCircles", "MoonlightStoneSmallCircles", "MoonlightStonebricksSquareCarved",
                ];
                for (var i = 0; i < patterns.Length; i++)
                    chunk.History[new Vector2i(i + 1, 0)] = [patterns[i]];

                using var buffer = new StringWriter();
                if (!loader.TrySaveMap(source.MapUid, buffer))
                    throw new InvalidOperationException("Failed to save the grid with legacy tile history.");

                using var reader = new StringReader(buffer.ToString());
                var options = DeserializationOptions.Default with { InitializeMaps = true };
                if (!loader.TryLoadMap(reader, nameof(TileHistoryMigrationTest), out var map, out var grids, options))
                    throw new InvalidOperationException("Failed to load the grid with legacy tile history.");

                restored = map.Value.Owner;
                grid = grids.Single();
                SEntMan.EnsureComponent<MoonlightGridStabilityComponent>(grid);
            });

            // Let the first stability job see the saved underlay before either layer is removed.
            await Server.WaitRunTicks(2);
            await Server.WaitAssertion(() =>
            {
                var history = SEntMan.GetComponent<TileHistoryComponent>(grid);
                var stack = history.ChunkHistory[cell].History[cell];
                Assert.That(stack.Select(id => id.Id), Is.EqualTo(new[] { "MoonlightStone", "FloorSteel" }));
                Assert.That(history.ChunkHistory[cell].History.Values.Select(layers => layers[0].Id),
                    Is.All.EqualTo("MoonlightStone"));
                var stability = SEntMan.GetComponent<MoonlightGridStabilityComponent>(grid);
                Assert.That(stability.Stability, Does.ContainKey(cell));
            });

            await Server.WaitPost(() =>
                firstRemoved = tiles.DeconstructTile(maps.GetTileRef(grid, cell), spawnItem: false));
            await Server.WaitAssertion(() =>
            {
                Assert.That(firstRemoved, Is.True);
                Assert.That(maps.GetTileRef(grid, cell).Tile.TypeId, Is.EqualTo(definitions["FloorSteel"].TileId));
            });

            await Server.WaitPost(() =>
                secondRemoved = tiles.DeconstructTile(maps.GetTileRef(grid, cell), spawnItem: false));
            await Server.WaitAssertion(() =>
            {
                Assert.That(secondRemoved, Is.True);
                Assert.That(maps.GetTileRef(grid, cell).Tile.TypeId, Is.EqualTo(definitions["MoonlightStone"].TileId));
                Assert.That(SEntMan.GetComponent<TileHistoryComponent>(grid).ChunkHistory[cell].History,
                    Does.Not.ContainKey(cell));
            });
        }
        finally
        {
            if (restored.IsValid())
                await Server.WaitPost(() => SEntMan.DeleteEntity(restored));
        }
    }

    [Test]
    public async Task UnknownLayerPreservesFloorAndStackWithoutSpawningAnItem()
    {
        var maps = SEntMan.System<SharedMapSystem>();
        var tiles = SEntMan.System<TileSystem>();
        var map = await Pair.CreateTestMap(initialized: true, "FloorSteel");
        var cell = Vector2i.Zero;
        var removed = false;
        var itemsBefore = 0;
        await Server.WaitPost(() =>
        {
            var history = SEntMan.GetComponent<TileHistoryComponent>(map.Grid);
            var chunk = history.ChunkHistory[cell] = new TileHistoryChunk();
            chunk.History[cell] = ["UnknownTileWithoutAlias"];
            SEntMan.EnsureComponent<MoonlightGridStabilityComponent>(map.Grid);
        });

        // An unknown foundation must not supply structural support.
        await Server.WaitRunTicks(2);
        await Server.WaitAssertion(() =>
        {
            var stability = SEntMan.GetComponent<MoonlightGridStabilityComponent>(map.Grid);
            Assert.That(stability.Stability, Does.Not.ContainKey(cell));
        });
        await Server.WaitPost(() =>
        {
            itemsBefore = SEntMan.Count<FloorTileComponent>();
            removed = tiles.DeconstructTile(maps.GetTileRef(map.Grid, cell));
        });
        await Server.WaitAssertion(() =>
        {
            Assert.That(removed, Is.False);
            Assert.That(maps.GetTileRef(map.Grid, cell).Tile, Is.EqualTo(map.Tile.Tile));
            var history = SEntMan.GetComponent<TileHistoryComponent>(map.Grid);
            var stack = history.ChunkHistory[cell].History[cell];
            Assert.That(stack.Single().Id, Is.EqualTo("UnknownTileWithoutAlias"));
            Assert.That(SEntMan.Count<FloorTileComponent>(), Is.EqualTo(itemsBefore));

            ProtoId<ExplosionPrototype> explosion = "Default";
            var damaged = new List<(Vector2i, Tile)>();
            (TileHistoryChunk Chunk, Vector2i Indices)? chunk = (history.ChunkHistory[cell], cell);
            SEntMan.System<ExplosionSystem>().DamageFloorTile(maps.GetTileRef(map.Grid, cell),
                100f, 1, true, damaged, SProtoMan.Index(explosion), history, ref chunk);
            Assert.That(damaged, Is.Empty);
            Assert.That(history.ChunkHistory[cell].History[cell].Single().Id, Is.EqualTo("UnknownTileWithoutAlias"));
        });
    }
}
