using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.Planet;
using Content.Server._Moonlight.ZCollapse;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Moonlight.Planet;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.Gravity;
using Content.Shared.Shuttles.Components;
using Content.Shared.Station.Components;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class PlanetaryGridSplitTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    [EnsureCVar(Side.Server, typeof(CVars), nameof(CVars.GridSplitting), true)]
    public async Task DetachedPlanetaryGridKeepsStationarySupportSettings()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var shuttles = em.System<ShuttleSystem>();
        var stationSystem = em.System<StationSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var tile = new Tile(definitions["Plating"].TileId);
        var planet = EntityUid.Invalid;
        var station = EntityUid.Invalid;

        try
        {
            await Server.WaitAssertion(() =>
            {
                planet = maps.CreateMap(out var planetId);
                em.EnsureComponent<MoonlightPlanetMapComponent>(planet);
                station = em.Spawn();
                var stationData = em.EnsureComponent<StationDataComponent>(station);
                var source = maps.CreateGridEntity(planet);
                var gravity = em.EnsureComponent<GravityComponent>(source);
                gravity.Inherent = true;
                gravity.Enabled = true;
                em.EnsureComponent<MoonlightZLevelRoofComponent>(source);
                stationSystem.AddAuxiliaryGridToStation(station, source);
                em.EnsureComponent<MoonlightGridStabilityComponent>(source);
                em.EnsureComponent<MoonlightFixedGridComponent>(source);
                shuttles.Toggle(source, em.GetComponent<ShuttleComponent>(source));
                var bridge = new Vector2i(2, 0);
                var end = new Vector2i(3, 0);

                maps.SetTiles(source, [(Vector2i.Zero, tile), (new Vector2i(1, 0), tile), (bridge, tile), (end, tile)]);
                var actor = em.SpawnAttachedTo(null, maps.GridTileToLocal(source, source.Comp, end));
                var tracker = em.EnsureComponent<StationTrackerComponent>(actor);
                Assert.That(tracker.Station, Is.EqualTo(station));
                maps.SetTile(source, bridge, Tile.Empty);

                var split = maps.GetAllGrids(planetId).Single(grid => grid.Owner != source.Owner);
                var splitGravity = em.GetComponent<GravityComponent>(split);
                Assert.That(splitGravity.Inherent, Is.True);
                Assert.That(splitGravity.Enabled, Is.True);
                Assert.That(em.HasComponent<MoonlightZLevelRoofComponent>(split), Is.True);
                Assert.That(em.GetComponent<StationMemberComponent>(split).Station, Is.EqualTo(station));
                Assert.That(stationData.AuxiliaryGrids.Contains(split.Owner), Is.True);
                Assert.That(stationData.Grids, Is.Empty);
                Assert.That(em.GetComponent<TransformComponent>(actor).GridUid, Is.EqualTo(split.Owner));
                Assert.That(tracker.Station, Is.EqualTo(station));
                Assert.That(em.HasComponent<MoonlightGridStabilityComponent>(split), Is.True);
                var cell = maps.GetAllTiles(split.Owner, split.Comp).First().GridIndices;
                var anchor = em.SpawnAttachedTo("StationAnchor", maps.GridTileToLocal(split.Owner, split.Comp, cell));
                var deactivate = new ChargedMachineDeactivatedEvent();
                em.EventBus.RaiseLocalEvent(anchor, ref deactivate);
                Assert.That(em.GetComponent<PhysicsComponent>(split).BodyType, Is.EqualTo(BodyType.Static));
                Assert.That(em.GetComponent<ShuttleComponent>(split).Enabled, Is.False);

                em.RemoveComponent<StationMemberComponent>(split.Owner);
                Assert.That(tracker.Station, Is.Null);
                Assert.That(tracker.LastStation, Is.EqualTo(station));
            });
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                if (planet.IsValid())
                    em.DeleteEntity(planet);
                if (station.IsValid())
                    em.DeleteEntity(station);
            });
        }
    }
}
