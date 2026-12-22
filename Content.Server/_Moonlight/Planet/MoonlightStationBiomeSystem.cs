using Content.Server._Moonlight.ZCollapse;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Server._Moonlight.ZLevels.Roof;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Parallax;
using Content.Server.Station.Events;
using Content.Server.Station.Systems;
using Content.Shared._Moonlight.Planet;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.Atmos;
using Content.Shared.Gravity;
using Content.Shared.Light.Components;
using Content.Shared.Parallax;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Moonlight.Planet;

/// <summary>
/// Configures the surface and underground biomes of a planetary station.
/// </summary>
public sealed partial class MoonlightStationBiomeSystem : EntitySystem
{
    [Dependency] private AtmosphereSystem _atmosphere = default!;
    [Dependency] private BiomeSystem _biome = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private StationSystem _station = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private MoonlightZLevelsSystem _zLevels = default!;
    [Dependency] private MoonlightPlanetaryLightingSystem _planetaryLighting = default!;
    [Dependency] private MoonlightZLevelsRoofSystem _zLevelsRoof = default!;

    public override void Initialize()
    {
        base.Initialize();

        // All station levels must be loaded before we assign terrain.
        SubscribeLocalEvent<MoonlightStationBiomeComponent, StationPostInitEvent>(OnStationPostInit,
            after: [typeof(MoonlightZLevelsSystem)]);
    }

    private void OnStationPostInit(Entity<MoonlightStationBiomeComponent> ent, ref StationPostInitEvent args)
    {
        if (_station.GetLargestGrid(args.Station.AsNullable(), mainOnly: true) is not { } gridUid ||
            Transform(gridUid).MapUid is not { } surfaceMapUid)
        {
            return;
        }

        var seed = ent.Comp.Seed ?? _random.Next();

        SetupBiome(gridUid, ent.Comp.Biome, seed);
        SetupSurfaceLevel(surfaceMapUid, ent.Comp);

        if (!_zLevels.TryGetMapNetwork(surfaceMapUid, out var network))
            return;

        SetupGridStability(network.Comp);
        if (_zLevels.TryMapUp(surfaceMapUid, out var constructionLevel))
            SetupSurfaceLevel(constructionLevel.Owner, ent.Comp);

        SetupUndergroundLevels(ent, network, seed);
        _planetaryLighting.TrySynchronizePlanetaryLighting(network);
    }

    private void SetupGridStability(MoonlightZMapNetworkComponent network)
    {
        foreach (var (depth, mapUid) in network.ZLevels)
        {
            if (depth < 0 || !TryComp<MapComponent>(mapUid, out var map))
                continue;

            foreach (var grid in _map.GetAllGrids(map.MapId))
            {
                EnsureComp<MoonlightGridStabilityComponent>(grid.Owner);
                if (TryComp<ShuttleComponent>(grid.Owner, out var shuttle) && !shuttle.Enabled)
                    EnsureComp<MoonlightFixedGridComponent>(grid.Owner);
            }
        }
    }

    private void SetupUndergroundLevels(
        Entity<MoonlightStationBiomeComponent> station,
        Entity<MoonlightZMapNetworkComponent> network,
        int seed)
    {
        var configuredDepths = new HashSet<int>();
        foreach (var level in station.Comp.UndergroundLevels)
        {
            if (level.Depth >= 0 || !configuredDepths.Add(level.Depth))
            {
                Log.Error($"Invalid or duplicate Moonlight underground depth {level.Depth} on {ToPrettyString(station)}.");
                continue;
            }

            if (!_zLevels.TryGetMapAtDepth(network.AsNullable(), level.Depth, out var mapUid))
            {
                Log.Error($"Moonlight underground map at depth {level.Depth} was not loaded.");
                continue;
            }

            if (level.Biome is { } biome)
            {
                if (!TryGetTerrainGrid(mapUid, out var grid))
                {
                    Log.Error($"Moonlight underground terrain grid at depth {level.Depth} was not loaded.");
                    continue;
                }

                SetupUndergroundTerrain(grid, level, biome, seed);
            }

            _zLevelsRoof.SetMapRoofAmbient(mapUid, level.MapLightColor);
            SetupMapEnvironment(mapUid, level.Temperature, level.Parallax);
        }
    }

    private void SetupUndergroundTerrain(
        EntityUid gridUid,
        MoonlightUndergroundLevelData level,
        ProtoId<BiomeTemplatePrototype> biome,
        int seed)
    {
        var marker = EnsureComp<MoonlightUndergroundBiomeComponent>(gridUid);
        marker.Depth = level.Depth;
        marker.LoadEntities = level.LoadEntities;
        marker.LoadDecals = level.LoadDecals;

        SetupBiome(gridUid, biome, seed);
        SetupTerrainGrid(gridUid);
        EnsureComp<MoonlightGridStabilityComponent>(gridUid);
    }

    private bool TryGetTerrainGrid(EntityUid mapUid, out Entity<MapGridComponent> grid)
    {
        if (TryComp<MapGridComponent>(mapUid, out var mapGrid))
        {
            grid = (mapUid, mapGrid);
            return true;
        }

        grid = default;
        if (!TryComp<MapComponent>(mapUid, out var map))
            return false;

        var largestChunkCount = -1;
        foreach (var candidate in _map.GetAllGrids(map.MapId))
        {
            if (candidate.Comp.ChunkCount <= largestChunkCount)
                continue;

            largestChunkCount = candidate.Comp.ChunkCount;
            grid = candidate;
        }

        return grid.Owner != EntityUid.Invalid;
    }

    private void SetupBiome(EntityUid gridUid, ProtoId<BiomeTemplatePrototype> template, int seed)
    {
        EnsureComp<MoonlightBiomeStreamingComponent>(gridUid);
        var biome = EnsureComp<BiomeComponent>(gridUid);
        _biome.SetSeed(gridUid, biome, seed, false);
        _biome.SetTemplate(gridUid, biome, _proto.Index(template));
    }

    private void SetupTerrainGrid(EntityUid gridUid)
    {
        var gravity = EnsureComp<GravityComponent>(gridUid);
        gravity.Enabled = true;
        gravity.Inherent = true;
        Dirty(gridUid, gravity);

        EnsureComp<RoofComponent>(gridUid);
        EnsureComp<MoonlightZLevelRoofComponent>(gridUid);
        RemCompDeferred<ImplicitRoofComponent>(gridUid);

        EnsureComp<SunShadowComponent>(gridUid);
        EnsureComp<SunShadowCycleComponent>(gridUid);
    }

    private void SetupSurfaceLevel(EntityUid mapUid, MoonlightStationBiomeComponent component)
    {
        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        foreach (var grid in _map.GetAllGrids(map.MapId))
            SetupTerrainGrid(grid.Owner);

        var light = EnsureComp<MapLightComponent>(mapUid);
        light.AmbientLightColor = component.MapLightColor;
        Dirty(mapUid, light);

        var cycle = EnsureComp<LightCycleComponent>(mapUid);
        if (cycle.OriginalColor == Color.Transparent)
            cycle.OriginalColor = component.MapLightColor;
        cycle.InitialOffset = false;
        Dirty(mapUid, cycle);

        var parallax = component.Parallax;
        if (string.IsNullOrEmpty(parallax) && TryComp<ParallaxComponent>(mapUid, out var existing))
            parallax = existing.Parallax;

        if (string.IsNullOrEmpty(parallax))
            parallax = "Dirt";

        SetupMapEnvironment(mapUid, Atmospherics.T20C, parallax);
    }

    private void SetupMapEnvironment(EntityUid mapUid, float temperature, string parallaxName)
    {
        EnsureComp<MoonlightPlanetMapComponent>(mapUid);

        var parallax = EnsureComp<ParallaxComponent>(mapUid);
        parallax.Parallax = parallaxName;
        Dirty(mapUid, parallax);

        _atmosphere.SetMapAtmosphere(mapUid, false, CreatePlanetAtmosphere(temperature));
    }

    private static GasMixture CreatePlanetAtmosphere(float temperature)
    {
        var moles = new float[Atmospherics.AdjustedNumberOfGases];
        moles[(int) Gas.Oxygen] = 21.824779f;
        moles[(int) Gas.Nitrogen] = 82.10312f;
        return new GasMixture(moles, temperature);
    }
}
