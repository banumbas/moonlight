using System;
using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Weather;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class RoofWeatherBatchTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          id: TestMoonlightWideRoof
          components:
          - type: Physics
            bodyType: Static
          - type: Fixtures
            fixtures:
              roof:
                shape: !type:PhysShapeAabb
                  bounds: "-2.4,-0.3,2.4,0.3"
                hard: false
          - type: IsRoof
            color: red
        """;

    [Test]
    public async Task RoofCandidatesPreserveOverhangingFixturesAndDynamicState()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var roofs = em.System<SharedRoofSystem>();
        var candidates = new HashSet<Vector2i>();
        var bounds = new Box2(-1, -1, 33, 9);
        EntityUid mapUid = default;
        Entity<MapGridComponent> grid = default;
        EntityUid entity = default;
        RoofComponent roof = default!;
        IsRoofComponent entityRoof = default!;

        void CheckColors()
        {
            roofs.GetRoofEntityTiles(grid, bounds, candidates);
            for (var x = 0; x < 32; x++)
            for (var y = 0; y < 8; y++)
            {
                var index = new Vector2i(x, y);
                Assert.That(roofs.GetColor((grid.Owner, grid.Comp, roof), index, candidates.Contains(index)),
                    Is.EqualTo(roofs.GetColor((grid.Owner, grid.Comp, roof), index)), $"Roof cell {index}");
                Assert.That(roofs.IsRooved((grid.Owner, grid.Comp, roof), index, candidates.Contains(index)),
                    Is.EqualTo(roofs.IsRooved((grid.Owner, grid.Comp, roof), index)), $"Roof occupancy {index}");
            }
        }

        try
        {
            await Server.WaitPost(() =>
            {
                mapUid = map.CreateMap();
                grid = map.CreateGridEntity(mapUid);
                grid.Comp.CanSplit = false;
                var tile = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
                var tiles = new List<(Vector2i, Tile)>();
                for (var x = 0; x < 32; x++)
                for (var y = 0; y < 8; y++)
                    tiles.Add((new Vector2i(x, y), tile));
                map.SetTiles(grid, grid.Comp, tiles);
                roof = em.EnsureComponent<RoofComponent>(grid);
                roofs.SetRoof((grid.Owner, grid.Comp, roof), new Vector2i(24, 1), true);
                entity = em.SpawnEntity("TestMoonlightWideRoof", new EntityCoordinates(grid, new Vector2(6.5f, 2.5f)));
                entityRoof = em.GetComponent<IsRoofComponent>(entity);
            });

            await Server.WaitAssertion(() =>
            {
                CheckColors();
                Assert.That(candidates.Contains(new Vector2i(4, 2)), Is.True,
                    "A sensor fixture must cover cells beyond its entity's anchor cell.");
                Assert.That(candidates.Contains(new Vector2i(24, 1)), Is.False,
                    "One sparse roof must not cause entity lookups throughout the viewport.");
                Assert.That(roofs.GetColor((grid.Owner, grid.Comp, roof), new Vector2i(24, 1), false),
                    Is.EqualTo(roof.Color), "Tile-mask roofs still apply outside the entity candidates.");
            });

            await Server.WaitPost(() =>
            {
                entityRoof.Color = Color.Blue;
                transform.SetWorldPositionRotation(grid, new Vector2(12f, -9f), Angle.FromDegrees(37));
                transform.SetLocalRotation(entity, Angle.FromDegrees(29));
            });
            await Server.WaitAssertion(() =>
            {
                CheckColors();
                Assert.That(roofs.GetColor((grid.Owner, grid.Comp, roof), new Vector2i(6, 2)), Is.EqualTo(Color.Blue));
            });

            await Server.WaitPost(() => entityRoof.Enabled = false);
            await Server.WaitAssertion(() =>
            {
                CheckColors();
                Assert.That(candidates, Is.Empty, "The next pass must discard disabled entity roofs immediately.");
            });

            await Server.WaitPost(() =>
            {
                entityRoof.Enabled = true;
                transform.SetLocalPosition(entity, new Vector2(19.5f, 3.5f));
                var fixtureless = em.SpawnEntity(null, new EntityCoordinates(grid, new Vector2(28.5f, 4.5f)));
                em.AddComponent<IsRoofComponent>(fixtureless).Color = Color.Green;
            });
            await Server.WaitAssertion(() =>
            {
                CheckColors();
                Assert.That(candidates.Contains(new Vector2i(19, 3)), Is.True);
                Assert.That(candidates.Contains(new Vector2i(6, 2)), Is.False,
                    "A moved roof must not leave candidates at its old position.");
                Assert.That(candidates.Contains(new Vector2i(28, 4)), Is.True,
                    "Fixture-less roofs must retain their point lookup semantics.");
                Assert.That(roofs.GetColor((grid.Owner, grid.Comp, roof), new Vector2i(28, 4)), Is.EqualTo(Color.Green));
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [Test]
    public async Task ContainedRoofCandidatesUseTheOuterContainersFootprint()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var containers = em.System<SharedContainerSystem>();
        var roofs = em.System<SharedRoofSystem>();
        var candidates = new HashSet<Vector2i>();
        EntityUid mapUid = default;
        Entity<MapGridComponent> grid = default;
        RoofComponent roof = default!;

        try
        {
            await Server.WaitPost(() =>
            {
                mapUid = map.CreateMap();
                grid = map.CreateGridEntity(mapUid);
                grid.Comp.CanSplit = false;
                var tile = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
                var tiles = new List<(Vector2i, Tile)>();
                for (var x = 0; x < 16; x++)
                for (var y = 0; y < 8; y++)
                    tiles.Add((new Vector2i(x, y), tile));
                map.SetTiles(grid, grid.Comp, tiles);
                roof = em.EnsureComponent<RoofComponent>(grid);

                var owner = em.SpawnEntity("TestMoonlightWideRoof", new EntityCoordinates(grid, new Vector2(6.5f, 2.5f)));
                em.GetComponent<IsRoofComponent>(owner).Enabled = false;
                var container = containers.EnsureContainer<Container>(owner, "roof-test");
                var item = em.SpawnEntity(null, new EntityCoordinates(grid, Vector2.Zero));
                Assert.That(containers.Insert(item, container), Is.True);
                var child = em.SpawnEntity(null, new EntityCoordinates(item, new Vector2(0, 2)));
                em.AddComponent<IsRoofComponent>(child).Color = Color.Green;
                transform.SetLocalRotation(child, Angle.FromDegrees(90));
                transform.SetWorldPositionRotation(grid, new Vector2(12, -9), Angle.FromDegrees(37));
            });

            await Server.WaitAssertion(() =>
            {
                roofs.GetRoofEntityTiles(grid, new Box2(-1, -1, 17, 9), candidates);
                for (var x = 0; x < 16; x++)
                for (var y = 0; y < 8; y++)
                {
                    var index = new Vector2i(x, y);
                    Assert.That(roofs.GetColor((grid.Owner, grid.Comp, roof), index, candidates.Contains(index)),
                        Is.EqualTo(roofs.GetColor((grid.Owner, grid.Comp, roof), index)), $"Contained roof cell {index}");
                    Assert.That(roofs.IsRooved((grid.Owner, grid.Comp, roof), index, candidates.Contains(index)),
                        Is.EqualTo(roofs.IsRooved((grid.Owner, grid.Comp, roof), index)), $"Contained roof occupancy {index}");
                }

                Assert.That(roofs.GetColor((grid.Owner, grid.Comp, roof), new Vector2i(4, 2)), Is.EqualTo(Color.Green),
                    "Lookup includes the enabled descendant over its disabled container's wide fixture.");
                Assert.That(candidates.Contains(new Vector2i(4, 2)), Is.True,
                    "The descendant's offset and rotation must not shrink its container's footprint.");
                Assert.That(candidates.Contains(new Vector2i(14, 2)), Is.False);
            });
        }
        finally
        {
            if (mapUid != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(mapUid));
        }
    }

    [Test]
    public async Task WeatherCandidatesRetainUpperFloorsAndAnchoredBlockers()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var roofs = em.System<SharedRoofSystem>();
        var weather = em.System<SharedWeatherSystem>();
        var candidates = new HashSet<Vector2i>();
        EntityUid network = default;
        Entity<MapGridComponent> lower = default;
        Entity<MapGridComponent> upper = default;
        RoofComponent roof = default!;

        bool CanAffect(Vector2i index)
        {
            Assert.That(map.TryGetTileRef(lower, lower.Comp, index, out var tile), Is.True);
            var exact = weather.CanWeatherAffect((lower.Owner, lower.Comp, roof), tile);
            var batched = weather.CanWeatherAffect((lower.Owner, lower.Comp, roof), tile, candidates.Contains(index));
            Assert.That(batched, Is.EqualTo(exact), $"Weather cell {index}");
            return batched;
        }

        try
        {
            await Server.WaitPost(() =>
            {
                var lowerMap = map.CreateMap();
                var upperMap = map.CreateMap();
                // Planetary weather runs on a combined map/grid. The existing tile-index
                // HasTileAbove overload reads that map's grid, rather than a child grid.
                lower = (lowerMap, em.EnsureComponent<MapGridComponent>(lowerMap));
                upper = map.CreateGridEntity(upperMap);
                lower.Comp.CanSplit = false;
                upper.Comp.CanSplit = false;
                var tile = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["FloorPlanetDirt"].TileId);
                for (var x = 0; x <= 12; x++)
                    map.SetTile(lower, new Vector2i(x, 1), tile);
                map.SetTile(upper, new Vector2i(5, 1), tile);

                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [lowerMap] = 0,
                    [upperMap] = 1,
                }), Is.True);

                roof = em.EnsureComponent<RoofComponent>(lower);
                roof.Data.Clear();
                em.SpawnEntity("WallSolid", new EntityCoordinates(lower, new Vector2(1.5f, 1.5f)));
                var blocker = em.SpawnEntity(null, new EntityCoordinates(lower, new Vector2(10.5f, 1.5f)));
                em.AddComponent<BlockWeatherComponent>(blocker);
                Assert.That(transform.AnchorEntity(blocker), Is.True);
            });

            await Server.WaitAssertion(() =>
            {
                roofs.GetRoofEntityTiles(lower, new Box2(-1, 0, 14, 3), candidates);
                Assert.That(CanAffect(new Vector2i(1, 1)), Is.False, "Entity roofs block weather.");
                Assert.That(CanAffect(new Vector2i(5, 1)), Is.False, "Upper floors block weather outside roof-entity cells.");
                Assert.That(CanAffect(new Vector2i(10, 1)), Is.False, "Anchored BlockWeather entities remain authoritative.");
                Assert.That(CanAffect(new Vector2i(12, 1)), Is.True, "Open dirt is affected by weather.");
            });

            await Server.WaitPost(() => transform.SetWorldPositionRotation(upper, new Vector2(20, -4), Angle.FromDegrees(90)));
            await Server.WaitAssertion(() =>
            {
                roofs.GetRoofEntityTiles(lower, new Box2(-1, 0, 14, 3), candidates);
                Assert.That(CanAffect(new Vector2i(5, 1)), Is.True,
                    "Moving an upper grid away must unblock weather on the next pass.");
            });
        }
        catch (Exception exception)
        {
            TestContext.Error.WriteLine(exception);
            throw;
        }
        finally
        {
            if (network != EntityUid.Invalid)
            {
                try
                {
                    await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                }
                catch (Exception exception)
                {
                    TestContext.Error.WriteLine($"Weather test cleanup failed: {exception}");
                    throw;
                }
            }
        }
    }
}
