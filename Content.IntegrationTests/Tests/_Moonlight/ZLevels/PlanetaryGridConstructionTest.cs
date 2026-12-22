using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.Client.Popups;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.CCVar;
using Content.Shared._Moonlight.Planet;
using Content.Shared.Charges.Systems;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.RCD;
using Content.Shared.Stacks;
using Content.Shared.Tag;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class PlanetaryGridConstructionTest : GameTest
{
    private static readonly EntProtoId Rod = "PartRodMetal";
    private static readonly EntProtoId Rcd = "RCD";
    private static readonly ProtoId<TagPrototype> Instant = "InstantDoAfters";

    public override PoolSettings PoolSettings => new() { Connected = true };

    [Test]
    [EnsureCVar(Side.Server, typeof(MoonlightCCVars), nameof(MoonlightCCVars.RestrictPlanetGridConstruction), true)]
    public async Task RodsAndRcdOnlyExtendExistingPlanetGrids()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var stacks = em.System<SharedStackSystem>();
        var charges = em.System<SharedChargesSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var planet = EntityUid.Invalid;
        var emptyDepth = EntityUid.Invalid;
        var network = EntityUid.Invalid;
        var space = EntityUid.Invalid;
        var adjacent = new Vector2i(1, 0);
        var diagonal = new Vector2i(1, 1);
        var freePosition = new Vector2(6.5f, 6.5f);

        try
        {
            await Server.WaitAssertion(() =>
            {
                planet = maps.CreateMap(out var planetId);
                em.EnsureComponent<MoonlightPlanetMapComponent>(planet);
                var grid = maps.CreateGridEntity(planet);
                maps.SetTile(grid, Vector2i.Zero, new Tile(definitions["Plating"].TileId));
                var start = maps.GridTileToLocal(grid, grid.Comp, Vector2i.Zero);
                var builder = em.SpawnAttachedTo(null, start);
                em.EnsureComponent<DoAfterComponent>(builder);
                em.System<TagSystem>().AddTag(builder, Instant);
                var rods = em.SpawnAttachedTo(Rod, start);
                stacks.SetCount((rods, null), 2);

                var corner = maps.GridTileToLocal(grid, grid.Comp, diagonal);
                Assert.That(Use(builder, rods, new EntityCoordinates(planet, freePosition)), Is.False);
                Assert.That(Use(builder, rods, corner), Is.False);
                Assert.That(stacks.GetCount(rods), Is.EqualTo(2));
                Assert.That(maps.GetAllGrids(planetId).Count(), Is.EqualTo(1));

                var rcd = em.SpawnAttachedTo(Rcd, start);
                em.EventBus.RaiseLocalEvent(rcd, new RCDSystemMessage("Plating") { Actor = builder });
                var initialCharges = charges.GetCurrentCharges(rcd);
                Assert.That(Use(builder, rcd, corner), Is.False);
                Assert.That(Use(builder, rcd, start), Is.False);
                Assert.That(charges.GetCurrentCharges(rcd), Is.EqualTo(initialCharges));
                Assert.That(maps.GetTileRef(grid, grid.Comp, diagonal).Tile.IsEmpty, Is.True);

                Assert.That(Use(builder, rods, maps.GridTileToLocal(grid, grid.Comp, adjacent)), Is.True);
                Assert.That(maps.GetTileRef(grid, grid.Comp, adjacent).Tile.TypeId, Is.EqualTo(definitions["Lattice"].TileId));
                Assert.That(stacks.GetCount(rods), Is.EqualTo(1));

                // The lattice now shares an edge with the previously rejected tile.
                Assert.That(Use(builder, rcd, corner), Is.True);
                var plating = definitions["PlatingRCD"].TileId;
                Assert.That(maps.GetTileRef(grid, grid.Comp, diagonal).Tile.TypeId, Is.EqualTo(plating));
                Assert.That(charges.GetCurrentCharges(rcd), Is.EqualTo(initialCharges - 1));
                Assert.That(maps.GetAllGrids(planetId).Count(), Is.EqualTo(1));

                var terrain = new Vector2i(0, 1);
                maps.SetTile(grid, terrain, new Tile(definitions["MoonlightQuartzBedrock"].TileId));
                Assert.That(Use(builder, rcd, maps.GridTileToLocal(grid, grid.Comp, terrain)), Is.True);
                Assert.That(maps.GetTileRef(grid, grid.Comp, terrain).Tile.TypeId, Is.EqualTo(plating));
                Assert.That(charges.GetCurrentCharges(rcd), Is.EqualTo(initialCharges - 2));

                emptyDepth = maps.CreateMap(out var emptyDepthId);
                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [planet] = -3,
                    [emptyDepth] = -4,
                }), Is.True);
                var emptyDepthPosition = new EntityCoordinates(emptyDepth, freePosition);
                var emptyDepthBuilder = em.SpawnAttachedTo(null, emptyDepthPosition);
                var emptyDepthRods = em.SpawnAttachedTo(Rod, emptyDepthPosition);
                Assert.That(Use(emptyDepthBuilder, emptyDepthRods, emptyDepthPosition), Is.False);
                Assert.That(maps.GetAllGrids(emptyDepthId), Is.Empty);

                space = maps.CreateMap(out var spaceId);
                var free = new EntityCoordinates(space, freePosition);
                var spaceBuilder = em.SpawnAttachedTo(null, free);
                var spaceRods = em.SpawnAttachedTo(Rod, free);
                Assert.That(Use(spaceBuilder, spaceRods, free), Is.True);
                Assert.That(maps.GetAllGrids(spaceId).Count(), Is.EqualTo(1));
            });
        }
        finally
        {
            if (network.IsValid())
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }

            await Server.WaitPost(() =>
            {
                if (em.EntityExists(planet))
                    em.DeleteEntity(planet);
                if (em.EntityExists(emptyDepth))
                    em.DeleteEntity(emptyDepth);
                if (em.EntityExists(space))
                    em.DeleteEntity(space);
            });
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    [EnsureCVar(Side.Server, typeof(MoonlightCCVars), nameof(MoonlightCCVars.RestrictPlanetGridConstruction), true)]
    public async Task BlockedFloorPlacementShowsPopup(bool useRcd)
    {
        const string messageId = "moonlight-floor-placement-extend-grid";
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var session = ServerSession!;
        var previousViewer = session.AttachedEntity;
        var planet = EntityUid.Invalid;
        var builder = EntityUid.Invalid;
        var item = EntityUid.Invalid;
        var click = EntityCoordinates.Invalid;

        try
        {
            await Server.WaitPost(() =>
            {
                planet = maps.CreateMap();
                em.EnsureComponent<MoonlightPlanetMapComponent>(planet);
                var location = new EntityCoordinates(planet, new Vector2(0.5f, 0.5f));
                builder = em.SpawnAttachedTo(null, location);
                item = em.SpawnAttachedTo(useRcd ? Rcd : Rod, location);
                if (useRcd)
                    em.EventBus.RaiseLocalEvent(item, new RCDSystemMessage("Plating") { Actor = builder });
                click = location.Offset(Vector2.UnitX);
                Server.PlayerMan.SetAttachedEntity(session, builder);
            });
            await RunUntilSynced();

            await Server.WaitAssertion(() => Assert.That(Use(builder, item, click), Is.False));
            await RunTicksSync(3);

            await Client.WaitAssertion(() =>
            {
                var localization = Client.ResolveDependency<ILocalizationManager>();
                Assert.That(localization.TryGetString(messageId, out var message), Is.True);
                var labels = CEntMan.System<PopupSystem>().WorldLabels;
                Assert.That(labels.Any(label => label.Text == message), Is.True);
            });
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                Server.PlayerMan.SetAttachedEntity(session, previousViewer);
                if (em.EntityExists(planet))
                    em.DeleteEntity(planet);
            });
        }
    }

    private bool Use(EntityUid user, EntityUid item, EntityCoordinates target)
    {
        var interaction = new AfterInteractEvent(user, item, null, target, canReach: true);
        Server.EntMan.EventBus.RaiseLocalEvent(item, interaction);
        return interaction.Handled;
    }
}
