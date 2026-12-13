using System;
using Content.IntegrationTests.Fixtures;
using Content.Server._Moonlight.Station;
using Content.Server.Parallax;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

#pragma warning disable RA0002 // The test controls biome unloading without advancing game time.

[TestFixture]
public sealed class PlanetaryFloorPlacementTest : GameTest
{
    private readonly ProtoId<BiomeTemplatePrototype> _terrain = "MoonlightBuildableTerrainTest";

    [TestPrototypes]
    private const string Prototypes = """
        - type: biomeTemplate
          id: MoonlightBuildableTerrainTest
          layers:
          - !type:BiomeTileLayer
            threshold: -1
            tile: MoonlightGrass
        """;

    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    public async Task FloorStackOnColdTerrainSurvivesUnloadAndRestoresGround()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var biomes = em.System<BiomeSystem>();
        var tileSystem = em.System<TileSystem>();
        var stacks = em.System<SharedStackSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var terrain = new Tile(definitions["MoonlightGrass"].TileId);
        var plating = definitions["Plating"].TileId;
        var floor = definitions["FloorSteel"].TileId;
        var coldCell = new Vector2i(1, 0);
        var minedCell = new Vector2i(0, 1);
        var mapUid = EntityUid.Invalid;

        try
        {
            await Server.WaitAssertion(() =>
            {
                mapUid = maps.CreateMap(runMapInit: false);
                biomes.EnsurePlanet(mapUid, Server.ProtoMan.Index(_terrain), 42);
                var streaming = em.EnsureComponent<MoonlightBiomeStreamingComponent>(mapUid);
                streaming.UnloadDelay = TimeSpan.Zero;
                streaming.WorkBudget = TimeSpan.FromSeconds(1);

                maps.InitializeMap(mapUid);
                var grid = em.GetComponent<MapGridComponent>(mapUid);
                maps.SetTile(mapUid, grid, Vector2i.Zero, terrain);
                maps.SetTile(mapUid, grid, minedCell, terrain);
                maps.SetTile(mapUid, grid, minedCell, Tile.Empty);

                var origin = maps.GridTileToLocal(mapUid, grid, Vector2i.Zero);
                var player = em.SpawnAttachedTo(null, origin);
                var item = em.SpawnAttachedTo("FloorTileItemSteel", origin);
                stacks.SetCount(item, 3);

                Assert.That(maps.GetTileRef(mapUid, grid, coldCell).Tile.IsEmpty, Is.True);
                Assert.That(PlaceTile(minedCell), Is.False, "A dug opening must not regenerate terrain to enable floor placement.");
                Assert.That(maps.GetTileRef(mapUid, grid, minedCell).Tile.IsEmpty, Is.True);
                Assert.That(stacks.GetCount(item), Is.EqualTo(3));

                Assert.That(PlaceTile(coldCell), Is.True);
                Assert.That(maps.GetTileRef(mapUid, grid, coldCell).Tile.TypeId, Is.EqualTo(plating));
                Assert.That(PlaceTile(coldCell), Is.True);
                Assert.That(maps.GetTileRef(mapUid, grid, coldCell).Tile.TypeId, Is.EqualTo(floor));
                Assert.That(stacks.GetCount(item), Is.EqualTo(1));

                for (var i = 0; i < 16; i++)
                    biomes.Update(0);

                Assert.That(streaming.PendingUnloads, Is.Empty);
                Assert.That(streaming.PartialLoads, Is.Empty);
                Assert.That(streaming.PartialUnloads, Is.Empty);
                Assert.That(maps.GetTileRef(mapUid, grid, coldCell).Tile.TypeId, Is.EqualTo(floor));
                Assert.That(tileSystem.PryTile(maps.GetTileRef(mapUid, grid, coldCell)), Is.True);
                Assert.That(maps.GetTileRef(mapUid, grid, coldCell).Tile.TypeId, Is.EqualTo(plating));
                Assert.That(tileSystem.DeconstructTile(maps.GetTileRef(mapUid, grid, coldCell), spawnItem: false), Is.True);
                Assert.That(maps.GetTileRef(mapUid, grid, coldCell).Tile.TypeId, Is.EqualTo(terrain.TypeId));

                bool PlaceTile(Vector2i cell)
                {
                    var target = maps.GridTileToLocal(mapUid, grid, cell);
                    var interaction = new AfterInteractEvent(player, item, null, target, canReach: true);
                    em.EventBus.RaiseLocalEvent(item, interaction);
                    return interaction.Handled;
                }
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }
}
