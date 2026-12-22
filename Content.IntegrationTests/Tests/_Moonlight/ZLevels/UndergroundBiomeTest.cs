using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server._Moonlight.Station;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Server.GameTicking;
using Content.Server.Parallax;
using Content.Server.Station.Systems;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.CCVar;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Content.Shared.Parallax;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Station.Components;
using Content.Shared._Moonlight.Station.Components;
using Robust.Shared.EntitySerialization;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class UndergroundBiomeTest : GameTest
{
    private static readonly string MapPrototypeId = "MoonlightThalweg";
    private static readonly ProtoId<BiomeTemplatePrototype> CaveBiome = "MoonlightUndergroundCaves";
    private static readonly ProtoId<BiomeTemplatePrototype> MagmaBiome = "MoonlightUndergroundMagma";
    private readonly ProtoId<BiomeTemplatePrototype> _caveDecalTestBiome = "MoonlightCaveDecalTest";

    [TestPrototypes]
    private const string CaveDecalTestPrototypes = """
        - type: biomeTemplate
          id: MoonlightCaveDecalTest
          layers:
          - !type:BiomeMetaLayer
            template: MoonlightCaveDecalLayersTest

        - type: biomeTemplate
          id: MoonlightCaveDecalLayersTest
          layers:
          - !type:BiomeEntityLayer
            threshold: -1
            allowedTiles: [MoonlightMagmaBasalt]
            entities: [MoonlightBiomeWallRock]
          - !type:BiomeDecalLayer
            threshold: -1
            allowedTiles: [MoonlightMagmaBasalt]
            decals: [Basalt1]
        """;

    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    public async Task CaveFissuresLeadToClearMagmaLandings()
    {
        var biomes = Server.EntMan.System<BiomeSystem>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var caves = Server.ProtoMan.Index(CaveBiome).Layers;
        var magma = Server.ProtoMan.Index(MagmaBiome).Layers;
        const int seed = 42;
        const string magmaCrystal = "MoonlightMagmaCrystal";

        await Server.WaitAssertion(() =>
        {
            var caveFissures = 0;
            var magmaFissures = 0;
            var oreCrystals = 0;
            var magmaCrystals = 0;
            var obsidianFissures = 0;
            var cardinal = new Vector2i[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };

            for (var x = 160; x < 288; x++)
            for (var y = 160; y < 288; y++)
            {
                var cell = new Vector2i(x, y);
                biomes.TryGetTile(cell, caves, seed, (Entity<MapGridComponent>?) null, out var caveTile);
                biomes.TryGetTile(cell, magma, seed, (Entity<MapGridComponent>?) null, out var magmaTile);
                if (caveTile is not { } upper || magmaTile is not { } lower)
                    throw new InvalidOperationException($"Missing underground terrain at {cell}.");

                var caveFloor = definitions[upper.TypeId].ID;
                var magmaFloor = definitions[lower.TypeId].ID;
                if (upper.IsEmpty)
                {
                    caveFissures++;
                    if (magmaFloor != "MoonlightCaveLedge" ||
                        biomes.TryGetEntity(cell, magma, lower, seed, (Entity<MapGridComponent>?) null, out _))
                        Assert.Fail($"The cave fissure at {cell} needs an unobstructed landing on −3.");
                }

                if (lower.IsEmpty)
                {
                    magmaFissures++;
                    if (cardinal.Count(offset =>
                            biomes.TryGetTile(cell + offset, magma, seed, (Entity<MapGridComponent>?) null, out var neighbor) &&
                            definitions[neighbor.Value.TypeId].ID == "MoonlightVolcanicObsidian") >= 2)
                    {
                        obsidianFissures++;
                    }
                }

                if (caveFloor is "MoonlightSnowDeepDeep" or "MoonlightIce" or "MoonlightSnow" or "MoonlightCobblestone")
                    Assert.Fail($"Found retired cave floor {caveFloor} on −2 at {cell}.");
                if (magmaFloor == "MoonlightCobblestone")
                    Assert.Fail($"Found a cobblestone floor on −3 at {cell}.");
                if (biomes.TryGetEntity(cell, caves, upper, seed, (Entity<MapGridComponent>?) null, out var caveEntity) &&
                    (caveEntity == "MoonlightCrystalSpawner" || caveEntity.StartsWith("MoonlightCrystalQuartz", StringComparison.Ordinal)))
                {
                    if (caveFloor != "MoonlightQuartzBedrock")
                        Assert.Fail($"The ore crystal at {cell} must grow on quartz-bearing bedrock.");
                    oreCrystals++;
                }

                if (!biomes.TryGetEntity(cell, magma, lower, seed, (Entity<MapGridComponent>?) null, out var magmaEntity))
                    continue;

                if (magmaEntity == "MoonlightCrystalSpawner" || magmaEntity.StartsWith("MoonlightCrystalQuartz", StringComparison.Ordinal))
                    Assert.Fail($"Found ordinary ore crystals on −3 at {cell}.");
                if (magmaEntity.StartsWith("Mob", StringComparison.Ordinal))
                    Assert.Fail($"Found a procedural mob on −3 at {cell}.");
                if (magmaEntity == "FloorLavaEntity" && magmaFloor == "MoonlightVolcanicObsidian")
                    Assert.Fail($"Found a lava pool in the obsidian fields at {cell}.");
                if (magmaEntity != magmaCrystal)
                    continue;

                magmaCrystals++;
                if (lower.IsEmpty || !cardinal.Any(offset =>
                        biomes.TryGetTile(cell + offset, magma, seed, (Entity<MapGridComponent>?) null, out var neighbor) &&
                        neighbor.Value.IsEmpty))
                    Assert.Fail($"The magma crystal at {cell} must stand beside an open fissure.");
            }

            Assert.That(caveFissures, Is.Positive);
            Assert.That(magmaFissures, Is.Positive);
            Assert.That(oreCrystals, Is.Positive);
            Assert.That(magmaCrystals, Is.Positive);
            Assert.That(obsidianFissures, Is.Positive, "True abyss openings should break up the obsidian floor.");
        });
    }

    [Test]
    public async Task DisabledDecalsDoNotSuppressCaveWall()
    {
        var em = Server.EntMan;
        var maps = em.System<SharedMapSystem>();
        var biomes = em.System<BiomeSystem>();
        var tileDefinitions = Server.ResolveDependency<ITileDefinitionManager>();
        EntityUid map = default;
        Entity<MapGridComponent> defaultGrid = default;
        Entity<MapGridComponent> undergroundGrid = default;

        try
        {
            await Server.WaitPost(() =>
            {
                map = maps.CreateMap(runMapInit: false);
                defaultGrid = maps.CreateGridEntity(map);
                undergroundGrid = maps.CreateGridEntity(map);
                em.EnsureComponent<MoonlightUndergroundBiomeComponent>(undergroundGrid);
            });

            await Server.WaitAssertion(() =>
            {
                var layers = Server.ProtoMan.Index(_caveDecalTestBiome).Layers;
                var basalt = new Tile(tileDefinitions["MoonlightMagmaBasalt"].TileId);
                Assert.That(biomes.TryGetEntity(Vector2i.Zero, layers, basalt, 42, defaultGrid, out _),
                    Is.False, "An enabled higher-priority decal still takes precedence.");
                Assert.That(biomes.TryGetEntity(Vector2i.Zero, layers, basalt, 42, undergroundGrid, out var wall),
                    Is.True, "An underground grid with decals disabled keeps the cave wall.");
                Assert.That(wall, Is.EqualTo("MoonlightBiomeWallRock"));
            });
        }
        finally
        {
            if (map != EntityUid.Invalid)
                await Server.WaitPost(() => em.DeleteEntity(map));
        }
    }

    [Test]
    [EnsureCVar(Side.Server, typeof(CCVars), nameof(CCVars.GridFill), false)]
    public async Task MoonlightUndergroundSetupContractsTest()
    {
        var server = Pair.Server;
        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var tileDefinitions = server.ResolveDependency<ITileDefinitionManager>();
        var ticker = entManager.System<GameTicker>();
        var mapSystem = entManager.System<SharedMapSystem>();
        var roofSystem = entManager.System<SharedRoofSystem>();
        var zLevels = entManager.System<MoonlightZLevelsSystem>();
        var stationSystem = entManager.System<StationSystem>();

        var networkUid = EntityUid.Invalid;
        var stationUid = EntityUid.Invalid;
        var surfaceMapUid = EntityUid.Invalid;
        Entity<MapGridComponent> surfaceGrid = default;

        try
        {
            await server.WaitPost(() =>
            {
                var options = DeserializationOptions.Default with { InitializeMaps = true };
                ticker.LoadGameMap(protoManager.Index<GameMapPrototype>(MapPrototypeId), out var surfaceMapId, options);

                surfaceGrid = mapSystem.GetAllGrids(surfaceMapId)
                    .MaxBy(grid => grid.Comp.ChunkCount);
                if (surfaceGrid.Owner == EntityUid.Invalid)
                    return;

                surfaceMapUid = entManager.GetComponent<TransformComponent>(surfaceGrid.Owner).MapUid ?? EntityUid.Invalid;
                if (surfaceMapUid == EntityUid.Invalid)
                    return;

                networkUid = entManager.GetComponent<MoonlightZMapComponent>(surfaceMapUid).NetworkUid;
                stationUid = entManager.GetComponent<StationMemberComponent>(surfaceGrid.Owner).Station;
            });
            await server.WaitRunTicks(2);

            await server.WaitAssertion(() =>
            {
                Assert.That(surfaceGrid.Owner, Is.Not.EqualTo(EntityUid.Invalid), "Moonlight surface has no terrain grid.");
                Assert.That(surfaceMapUid, Is.Not.EqualTo(EntityUid.Invalid), "Moonlight surface grid has no parent map.");
                Assert.That(networkUid, Is.Not.EqualTo(EntityUid.Invalid), "Moonlight surface map has no Z-network.");

                var surfaceZMap = entManager.GetComponent<MoonlightZMapComponent>(surfaceMapUid);
                var network = entManager.GetComponent<MoonlightZMapNetworkComponent>(networkUid);

                Assert.Multiple(() =>
                {
                    Assert.That(surfaceZMap.Depth, Is.Zero);
                    Assert.That(network.ZLevels.Keys, Is.EquivalentTo(new[] { -4, -3, -2, -1, 0, 1, 2 }));
                    Assert.That(network.SortedMin, Is.EqualTo(-4));
                    Assert.That(network.SortedMax, Is.EqualTo(2));
                    Assert.That(network.SortedZLevels, Has.Count.EqualTo(7));
                });

                var lowestMapUid = network.ZLevels[-4]!.Value;
                var lowestMap = entManager.GetComponent<MapComponent>(lowestMapUid);
                var lowestZMap = entManager.GetComponent<MoonlightZMapComponent>(lowestMapUid);
                var lowestGrids = mapSystem.GetAllGrids(lowestMap.MapId).ToArray();
                Assert.Multiple(() =>
                {
                    Assert.That(lowestZMap.MapAbove, Is.EqualTo(network.ZLevels[-3]));
                    Assert.That(lowestZMap.MapBelow, Is.Null);
                    Assert.That(lowestGrids.All(grid => grid.Comp.ChunkCount == 0), Is.True);
                    Assert.That(lowestGrids.Any(grid => entManager.HasComponent<BiomeComponent>(grid)), Is.False);
                    Assert.That(entManager.GetComponent<ParallaxComponent>(lowestMapUid).Parallax, Is.EqualTo("MoonlightMagma"));
                });

                var surfaceBiome = entManager.GetComponent<BiomeComponent>(surfaceGrid.Owner);
                var surfaceLight = entManager.GetComponent<MapLightComponent>(surfaceMapUid);
                var surfaceCycle = entManager.GetComponent<LightCycleComponent>(surfaceMapUid);
                var stationData = entManager.GetComponent<StationDataComponent>(stationUid);
                Assert.Multiple(() =>
                {
                    Assert.That(surfaceBiome.Template?.Id, Is.EqualTo("GrasslandsMoonlight"));
                    Assert.That(surfaceCycle.OriginalColor, Is.EqualTo(Color.FromHex("#E0A0C0")),
                        "Station setup must preserve the authored planetary light palette.");
                });

                var expectedLevels = new Dictionary<int,
                    (string Template, bool LoadEntities, bool LoadDecals, string Parallax, Color RoofColor)>
                {
                    [-1] = ("MoonlightUndergroundDirtStone", true, false, "MoonlightUndergroundStone", Color.FromHex("#050505")),
                    [-2] = ("MoonlightUndergroundCaves", true, false, "MoonlightUndergroundStone", Color.FromHex("#050505")),
                    [-3] = ("MoonlightUndergroundMagma", true, false, "MoonlightMagma", Color.FromHex("#48160c")),
                };

                foreach (var (depth, expected) in expectedLevels)
                {
                    Assert.That(network.ZLevels.TryGetValue(depth, out var undergroundMapUid), Is.True);
                    Assert.That(undergroundMapUid, Is.Not.Null, $"No map exists at depth {depth}.");

                    var mapUid = undergroundMapUid!.Value;
                    var zMap = entManager.GetComponent<MoonlightZMapComponent>(mapUid);
                    var undergroundGrid = GetTerrainGrid(mapUid, entManager, mapSystem);
                    var marker = entManager.GetComponent<MoonlightUndergroundBiomeComponent>(undergroundGrid.Owner);
                    var biome = entManager.GetComponent<BiomeComponent>(undergroundGrid.Owner);
                    var mapLight = entManager.GetComponent<MapLightComponent>(mapUid);
                    var lightCycle = entManager.GetComponent<LightCycleComponent>(mapUid);
                    var shadowCycle = entManager.GetComponent<SunShadowCycleComponent>(undergroundGrid.Owner);
                    var roof = entManager.GetComponent<RoofComponent>(undergroundGrid.Owner);

                    Assert.Multiple(() =>
                    {
                        Assert.That(zMap.Depth, Is.EqualTo(depth));
                        Assert.That(zMap.MapAbove, Is.EqualTo(network.ZLevels[depth + 1]));
                        Assert.That(zMap.MapBelow, Is.EqualTo(network.ZLevels[depth - 1]));
                        Assert.That(marker.Depth, Is.EqualTo(depth));
                        Assert.That(marker.LoadEntities, Is.EqualTo(expected.LoadEntities));
                        Assert.That(marker.LoadDecals, Is.EqualTo(expected.LoadDecals));
                        Assert.That(biome.Template?.Id, Is.EqualTo(expected.Template));
                        Assert.That(biome.Seed, Is.EqualTo(surfaceBiome.Seed), "All station biomes must share one seed.");
                        Assert.That(entManager.GetComponent<ParallaxComponent>(mapUid).Parallax, Is.EqualTo(expected.Parallax));
                        Assert.That(entManager.HasComponent<StationAuxiliaryGridComponent>(undergroundGrid.Owner), Is.True);
                        Assert.That(entManager.GetComponent<StationMemberComponent>(undergroundGrid.Owner).Station,
                            Is.EqualTo(stationUid));
                        Assert.That(stationData.Grids, Does.Not.Contain(undergroundGrid.Owner));
                        Assert.That(stationData.AuxiliaryGrids, Does.Contain(undergroundGrid.Owner));
                        Assert.That(entManager.HasComponent<SunShadowComponent>(undergroundGrid.Owner), Is.True);
                        Assert.That(mapLight.AmbientLightColor, Is.EqualTo(surfaceLight.AmbientLightColor));
                        Assert.That(roof.Color, Is.EqualTo(expected.RoofColor));
                        AssertLightCyclesEqual(surfaceCycle, lightCycle);
                        Assert.That(shadowCycle.Duration, Is.EqualTo(surfaceCycle.Duration));
                        Assert.That(shadowCycle.Offset, Is.EqualTo(surfaceCycle.Offset));
                    });

                    AssertAlignedTileCenter(Vector2i.Zero, surfaceGrid, undergroundGrid, mapSystem, depth);
                    AssertAlignedTileCenter(new Vector2i(7, 7), surfaceGrid, undergroundGrid, mapSystem, depth);
                }

                foreach (var mapUid in network.SortedZLevels)
                {
                    if (!mapUid.IsValid())
                        continue;

                    var mapLight = entManager.GetComponent<MapLightComponent>(mapUid);
                    var lightCycle = entManager.GetComponent<LightCycleComponent>(mapUid);
                    var mapShadowCycle = entManager.GetComponent<SunShadowCycleComponent>(mapUid);
                    Assert.Multiple(() =>
                    {
                        Assert.That(mapLight.AmbientLightColor, Is.EqualTo(surfaceLight.AmbientLightColor));
                        AssertLightCyclesEqual(surfaceCycle, lightCycle);
                        Assert.That(mapShadowCycle.Duration, Is.EqualTo(surfaceCycle.Duration));
                        Assert.That(mapShadowCycle.Offset, Is.EqualTo(surfaceCycle.Offset));
                    });

                    if (!entManager.TryGetComponent<MapComponent>(mapUid, out var map))
                        continue;

                    foreach (var grid in mapSystem.GetAllGrids(map.MapId))
                    {
                        if (!entManager.HasComponent<MoonlightZLevelRoofComponent>(grid.Owner))
                            continue;

                        var gridShadowCycle = entManager.GetComponent<SunShadowCycleComponent>(grid.Owner);
                        Assert.Multiple(() =>
                        {
                            Assert.That(entManager.HasComponent<SunShadowComponent>(grid.Owner), Is.True);
                            Assert.That(gridShadowCycle.Duration, Is.EqualTo(surfaceCycle.Duration));
                            Assert.That(gridShadowCycle.Offset, Is.EqualTo(surfaceCycle.Offset));
                        });
                    }
                }

                Assert.That(stationSystem.GetLargestGrid(stationUid), Is.EqualTo(surfaceGrid.Owner),
                    "Explored underground terrain must never replace the station's primary grid.");
            });

            Entity<MapGridComponent> lateMagmaGrid = default;
            EntityUid magmaMapUid = default;
            await server.WaitPost(() =>
            {
                var network = entManager.GetComponent<MoonlightZMapNetworkComponent>(networkUid);
                magmaMapUid = network.ZLevels[-3]!.Value;
                lateMagmaGrid = mapSystem.CreateGridEntity(magmaMapUid);
            });
            await server.WaitRunTicks(2);
            await server.WaitAssertion(() =>
            {
                var surfaceCycle = entManager.GetComponent<LightCycleComponent>(surfaceMapUid);
                var shadowCycle = entManager.GetComponent<SunShadowCycleComponent>(magmaMapUid);
                Assert.Multiple(() =>
                {
                    Assert.That(entManager.GetComponent<RoofComponent>(lateMagmaGrid.Owner).Color,
                        Is.EqualTo(Color.FromHex("#48160c")),
                        "A late terrain grid must inherit its map level's underground ambient.");
                    Assert.That(entManager.HasComponent<SunShadowComponent>(magmaMapUid), Is.True);
                    Assert.That(shadowCycle.Duration, Is.EqualTo(surfaceCycle.Duration));
                    Assert.That(shadowCycle.Offset, Is.EqualTo(surfaceCycle.Offset));
                });
            });

            RoofOpening? opening = null;
            Entity<MapGridComponent> shallowUnderground = default;
            await server.WaitPost(() =>
            {
                var network = entManager.GetComponent<MoonlightZMapNetworkComponent>(networkUid);
                var undergroundMapUid = network.ZLevels[-1]!.Value;
                shallowUnderground = GetTerrainGrid(undergroundMapUid, entManager, mapSystem);
                opening = FindRoofOpening(
                    surfaceGrid,
                    shallowUnderground,
                    network,
                    zLevels,
                    mapSystem,
                    entManager,
                    tileDefinitions);
            });
            await server.WaitAssertion(() =>
            {
                Assert.That(opening, Is.Not.Null,
                    "Moonlight surface has no opaque tile in a column left open by every higher Z-level.");
            });

            var roofOpening = opening!.Value;
            var stone = new Tile(tileDefinitions["MoonlightStone"].TileId);

            await server.WaitPost(() =>
                mapSystem.SetTile(shallowUnderground, roofOpening.UndergroundIndex, Tile.Empty));
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                var hasTile = mapSystem.TryGetTileRef(
                    shallowUnderground.Owner,
                    shallowUnderground.Comp,
                    roofOpening.UndergroundIndex,
                    out var tileRef);
                Assert.That(!hasTile || tileRef.Tile.IsEmpty, Is.True,
                    "The streaming contract requires an empty lower cell before adding terrain.");
            });

            await server.WaitPost(() =>
                mapSystem.SetTile(shallowUnderground, roofOpening.UndergroundIndex, stone));
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                var roof = entManager.GetComponent<RoofComponent>(shallowUnderground.Owner);
                Assert.That(
                    roofSystem.GetColor((shallowUnderground.Owner, shallowUnderground.Comp, roof),
                        roofOpening.UndergroundIndex,
                        false),
                    Is.EqualTo(Color.FromHex("#050505")),
                    "A lower tile streamed after an opaque surface tile must be roofed immediately.");
            });

            await server.WaitPost(() => mapSystem.SetTile(surfaceGrid, roofOpening.SurfaceIndex, Tile.Empty));
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                var roof = entManager.GetComponent<RoofComponent>(shallowUnderground.Owner);
                Assert.That(
                    roofSystem.GetColor((shallowUnderground.Owner, shallowUnderground.Comp, roof),
                        roofOpening.UndergroundIndex,
                        false),
                    Is.Null,
                    "Opening the surface must expose the lower tile to planetary light.");
            });

            await server.WaitPost(() =>
                mapSystem.SetTile(surfaceGrid, roofOpening.SurfaceIndex, roofOpening.CoveringTile));
            await server.WaitRunTicks(1);
            await server.WaitAssertion(() =>
            {
                var roof = entManager.GetComponent<RoofComponent>(shallowUnderground.Owner);
                Assert.That(
                    roofSystem.GetColor((shallowUnderground.Owner, shallowUnderground.Comp, roof),
                        roofOpening.UndergroundIndex,
                        false),
                    Is.EqualTo(Color.FromHex("#050505")),
                    "Closing the surface opening must restore the lower roof mask.");
            });
        }
        finally
        {
            if (networkUid != EntityUid.Invalid)
            {
                await server.WaitPost(() => zLevels.DeleteMapNetwork(networkUid));
                await server.WaitRunTicks(2);
            }

            if (stationUid != EntityUid.Invalid)
            {
                await server.WaitPost(() =>
                {
                    if (entManager.EntityExists(stationUid))
                        entManager.DeleteEntity(stationUid);
                });
                await server.WaitRunTicks(1);
            }
        }
    }

    private static RoofOpening? FindRoofOpening(
        Entity<MapGridComponent> surface,
        Entity<MapGridComponent> underground,
        MoonlightZMapNetworkComponent network,
        MoonlightZLevelsSystem zLevels,
        SharedMapSystem mapSystem,
        IEntityManager entManager,
        ITileDefinitionManager tileDefinitions)
    {
        foreach (var tileRef in mapSystem.GetAllTiles(surface.Owner, surface.Comp))
        {
            if (tileRef.Tile.IsEmpty ||
                tileDefinitions[tileRef.Tile.TypeId] is not ContentTileDefinition { Transparent: false })
            {
                continue;
            }

            var worldTile = zLevels.GridTileToWorldTile(surface.Owner, surface.Comp, tileRef.GridIndices);
            if (HasOtherOpaqueTileAtOrAboveSurface(
                    surface,
                    tileRef.GridIndices,
                    worldTile,
                    network,
                    mapSystem,
                    entManager,
                    tileDefinitions))
            {
                continue;
            }

            var undergroundMapId = entManager.GetComponent<TransformComponent>(underground.Owner).MapID;
            var worldPosition = new Vector2(worldTile.X + 0.5f, worldTile.Y + 0.5f);
            var undergroundIndex = mapSystem.TileIndicesFor(
                underground.Owner,
                underground.Comp,
                new MapCoordinates(worldPosition, undergroundMapId));
            return new RoofOpening(tileRef.GridIndices, undergroundIndex, tileRef.Tile);
        }

        return null;
    }

    private static bool HasOtherOpaqueTileAtOrAboveSurface(
        Entity<MapGridComponent> surface,
        Vector2i surfaceIndex,
        Vector2i worldTile,
        MoonlightZMapNetworkComponent network,
        SharedMapSystem mapSystem,
        IEntityManager entManager,
        ITileDefinitionManager tileDefinitions)
    {
        var worldPosition = new Vector2(worldTile.X + 0.5f, worldTile.Y + 0.5f);

        foreach (var (depth, mapUid) in network.ZLevels)
        {
            if (depth < 0 || mapUid is not { } validMapUid ||
                !entManager.TryGetComponent<MapComponent>(validMapUid, out var map))
            {
                continue;
            }

            foreach (var grid in mapSystem.GetAllGrids(map.MapId))
            {
                var localIndex = mapSystem.TileIndicesFor(
                    grid.Owner,
                    grid.Comp,
                    new MapCoordinates(worldPosition, map.MapId));

                if (depth == 0 && grid.Owner == surface.Owner && localIndex == surfaceIndex)
                    continue;

                if (!mapSystem.TryGetTileRef(grid.Owner, grid.Comp, localIndex, out var tileRef) ||
                    tileRef.Tile.IsEmpty ||
                    tileDefinitions[tileRef.Tile.TypeId] is not ContentTileDefinition { Transparent: false })
                {
                    continue;
                }

                return true;
            }
        }

        return false;
    }

    private static void AssertLightCyclesEqual(LightCycleComponent expected, LightCycleComponent actual)
    {
        Assert.Multiple(() =>
        {
            Assert.That(actual.OriginalColor, Is.EqualTo(expected.OriginalColor));
            Assert.That(actual.Duration, Is.EqualTo(expected.Duration));
            Assert.That(actual.Offset, Is.EqualTo(expected.Offset));
            Assert.That(actual.Enabled, Is.EqualTo(expected.Enabled));
            Assert.That(actual.InitialOffset, Is.False);
            Assert.That(actual.MinLightLevel, Is.EqualTo(expected.MinLightLevel));
            Assert.That(actual.MaxLightLevel, Is.EqualTo(expected.MaxLightLevel));
            Assert.That(actual.ClipLight, Is.EqualTo(expected.ClipLight));
            Assert.That(actual.ClipLevel, Is.EqualTo(expected.ClipLevel));
            Assert.That(actual.MinLevel, Is.EqualTo(expected.MinLevel));
            Assert.That(actual.MaxLevel, Is.EqualTo(expected.MaxLevel));
        });
    }

    private static Entity<MapGridComponent> GetTerrainGrid(
        EntityUid mapUid,
        IEntityManager entManager,
        SharedMapSystem mapSystem)
    {
        if (entManager.TryGetComponent<MapGridComponent>(mapUid, out var combinedGrid))
            return (mapUid, combinedGrid);

        var map = entManager.GetComponent<MapComponent>(mapUid);
        return mapSystem.GetAllGrids(map.MapId).MaxBy(grid => grid.Comp.ChunkCount);
    }

    private static void AssertAlignedTileCenter(
        Vector2i indices,
        Entity<MapGridComponent> surface,
        Entity<MapGridComponent> underground,
        SharedMapSystem mapSystem,
        int depth)
    {
        var surfacePosition = mapSystem.GridTileToWorldPos(surface.Owner, surface.Comp, indices);
        var undergroundPosition = mapSystem.GridTileToWorldPos(underground.Owner, underground.Comp, indices);

        Assert.Multiple(() =>
        {
            Assert.That(undergroundPosition.X, Is.EqualTo(surfacePosition.X).Within(0.0001f),
                $"X tile-center alignment differs at depth {depth} for {indices}.");
            Assert.That(undergroundPosition.Y, Is.EqualTo(surfacePosition.Y).Within(0.0001f),
                $"Y tile-center alignment differs at depth {depth} for {indices}.");
        });
    }

    private readonly record struct RoofOpening(
        Vector2i SurfaceIndex,
        Vector2i UndergroundIndex,
        Tile CoveringTile);
}
