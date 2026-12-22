using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._Moonlight.Planet;
using Content.Server.Parallax;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.Parallax.Biomes;
using Content.Shared.RCD;
using Content.Shared.Tag;
using Content.Shared.Tiles;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class PlanetaryTileConstructionTest : InteractionTest
{
    private static readonly ProtoId<RCDPrototype> PlatingRecipe = "Plating";

    [TestCase("FloorBasalt")]
    [TestCase("FloorChromite")]
    [TestCase("FloorIce")]
    [TestCase("MoonlightGrass")]
    public async Task SteelTilesAddPlatingThenFloor(string terrain)
    {
        await SetTile(terrain, grid: MapData.Grid);
        await InteractUsing(FloorItem);
        await AssertTile(Plating);
        await InteractUsing(FloorItem);
        await AssertTile(Floor);
    }

    [Test]
    public async Task RcdCanOnlyPlacePlatingAfterRockIsRemoved()
    {
        await SetTile("MoonlightMagmaBasalt", grid: MapData.Grid);
        var wall = await SpawnTarget("MoonlightBiomeWallRock");
        var rcd = await PlaceInHands("RCD");
        var recipe = ProtoMan.Index(PlatingRecipe);
        var charges = SEntMan.System<SharedChargesSystem>();
        var before = charges.GetCurrentCharges(ToServer(rcd));

        await UseInHand();
        await RunTicks(3);
        await SendBui(RcdUiKey.Key, new RCDSystemMessage(PlatingRecipe), rcd);
        await CloseBui(RcdUiKey.Key, rcd);
        await Interact();
        await RunSeconds(recipe.Delay + 1);
        await AssertTile("MoonlightMagmaBasalt");
        Assert.That(SEntMan.EntityExists(ToServer(wall)), Is.True);
        Assert.That(charges.GetCurrentCharges(ToServer(rcd)), Is.EqualTo(before));

        await Delete(wall);
        Target = null;
        await Interact();
        await RunSeconds(recipe.Delay + 1);
        await AssertTile(PlatingRCD);
        Assert.That(charges.GetCurrentCharges(ToServer(rcd)), Is.EqualTo(before - recipe.Cost));
    }
}

[TestFixture]
public sealed class StreamedRockConstructionTest : GameTest
{
    private readonly ProtoId<BiomeTemplatePrototype> _rockTerrain = "MoonlightRockConstructionTest";
    private static readonly ProtoId<TagPrototype> Instant = "InstantDoAfters";

    [TestPrototypes]
    private const string Prototypes = """
        - type: biomeTemplate
          id: MoonlightRockConstructionTest
          layers:
          - !type:BiomeTileLayer
            threshold: -1
            tile: MoonlightMagmaBasalt
          - !type:BiomeEntityLayer
            threshold: -1
            allowedTiles: [MoonlightMagmaBasalt]
            entities: [MoonlightBiomeWallRock]
        """;

    public override PoolSettings PoolSettings => PsDisconnected;

    [TestCase(true)]
    [TestCase(false)]
    public async Task RejectedRcdPlacementPreservesRockAfterReload(bool clickLoadedWall)
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var biomes = em.System<BiomeSystem>();
        var charges = em.System<SharedChargesSystem>();
        var tiles = Server.ResolveDependency<ITileDefinitionManager>();
        var planet = EntityUid.Invalid;

        try
        {
            await Server.WaitAssertion(() =>
            {
                planet = maps.CreateMap(runMapInit: false);
                biomes.EnsurePlanet(planet, Server.ProtoMan.Index(_rockTerrain), 42);
                var streaming = em.EnsureComponent<MoonlightBiomeStreamingComponent>(planet);
#pragma warning disable RA0002 // Control unloading without advancing game time.
                streaming.UnloadDelay = TimeSpan.Zero;
                streaming.WorkBudget = TimeSpan.FromSeconds(1);
#pragma warning restore RA0002
                maps.InitializeMap(planet);

                var grid = em.GetComponent<MapGridComponent>(planet);
                var target = new Vector2i(1, 0);
                maps.SetTile(planet, grid, Vector2i.Zero, new Tile(tiles["Plating"].TileId));
                var origin = maps.GridTileToLocal(planet, grid, Vector2i.Zero);
                var destination = maps.GridTileToLocal(planet, grid, target);
                var user = em.SpawnAttachedTo(null, origin);
                em.EnsureComponent<DoAfterComponent>(user);
                em.System<TagSystem>().AddTag(user, Instant);
                var rcd = em.SpawnAttachedTo("RCD", origin);
                em.EventBus.RaiseLocalEvent(rcd, new RCDSystemMessage("Plating") { Actor = user });
                var before = charges.GetCurrentCharges(rcd);

                var prepare = new MoonlightPrepareFloorPlacementEvent(target);
                EntityUid? clicked = null;
                if (clickLoadedWall)
                {
                    em.EventBus.RaiseLocalEvent(planet, ref prepare);
                    clicked = GetWall();
                }

                var use = new AfterInteractEvent(user, rcd, clicked, destination, canReach: true);
                em.EventBus.RaiseLocalEvent(rcd, use);
                Assert.That(use.Handled, Is.False);
                Assert.That(charges.GetCurrentCharges(rcd), Is.EqualTo(before));
                Assert.That(maps.GetTileRef(planet, grid, target).Tile.TypeId, Is.EqualTo(tiles["MoonlightMagmaBasalt"].TileId));
                var wall = GetWall();

#pragma warning disable RA0002 // Unload the chunk without advancing game time.
                for (var i = 0; i < 16; i++)
                    biomes.Update(0);
#pragma warning restore RA0002
                Assert.That(em.EntityExists(wall), Is.False);
                em.EventBus.RaiseLocalEvent(planet, ref prepare);
                Assert.That(GetWall(), Is.Not.EqualTo(wall));

                EntityUid GetWall() => maps.GetAnchoredEntities((planet, grid), target)
                    .Single(id => em.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID == "MoonlightBiomeWallRock");
            });
        }
        finally
        {
            if (planet.IsValid())
                await Server.WaitPost(() => em.DeleteEntity(planet));
        }
    }
}
