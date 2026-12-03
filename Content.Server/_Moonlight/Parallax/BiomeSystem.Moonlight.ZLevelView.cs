using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server._Moonlight.Station;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.Vehicles;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.Ghost;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Utility;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    [Dependency] private EntityQuery<MoonlightZMapComponent> _moonlightZMapQuery = default!;
    [Dependency] private EntityQuery<MoonlightZLevelHighGroundComponent> _moonlightHighGroundQuery = default!;
    [Dependency] private MoonlightZLevelsSystem _moonlightZLevels = default!;
    [Dependency] private MoonlightVehicleSystem _moonlightVehicles = default!;
    [Dependency] private EntityQuery<EyeComponent> _eyeQuery = default!;
    [Dependency] private EntityQuery<PhysicsComponent> _physicsQuery = default!;
    private readonly HashSet<EntityUid> _moonlightHandledVehicleAnchors = new();
    private readonly List<MapCoordinates> _moonlightVehicleExitCoordinates = new();
    private readonly HashSet<Vector2i> _moonlightZCacheBatch = new();
    private readonly Dictionary<EntityUid, TimeSpan> _moonlightPendingOpeningCacheRefreshes = new();
    private readonly List<EntityUid> _moonlightStalePendingOpeningCacheViewers = new();
    private TimeSpan _moonlightNextPendingOpeningCachePrune;
    private const int MaxMoonlightZLevelCachedChunks = MoonlightChunkCells * 4;

    private void PrecollectMoonlightOpeningStreamingBudgets(
        EntityUid? zEyeSourceMap,
        TransformComponent viewerXform,
        Vector2 worldPos)
    {
        if (zEyeSourceMap is not { } sourceMap ||
            viewerXform.MapUid is not { } viewerMap ||
            !_moonlightZMapQuery.TryComp(sourceMap, out var sourceZ) ||
            !_moonlightZMapQuery.TryComp(viewerMap, out var viewerZ) ||
            viewerZ.Depth >= sourceZ.Depth)
        {
            return;
        }

        var levelsToCheck = sourceZ.Depth - viewerZ.Depth;
        for (var offset = 0; offset < levelsToCheck; offset++)
        {
            EntityUid openingMap;
            if (offset == 0)
            {
                openingMap = sourceMap;
            }
            else if (!_moonlightZLevels.TryMapOffset((sourceMap, sourceZ), -offset, out var intermediate))
            {
                return;
            }
            else
            {
                openingMap = intermediate.Owner;
            }

            if (TryGetMoonlightMapBiome(
                    openingMap,
                    worldPos,
                    out var openingGridUid,
                    out _,
                    out _) &&
                _moonlightStreamingQuery.TryComp(openingGridUid, out var openingStreaming))
            {
                IncludeMoonlightStreamingBudget(openingStreaming);
            }
        }
    }

    private void OnMoonlightVehiclePrepareExit(MoonlightVehiclePrepareExitEvent args)
    {
        if (!_mapSystem.TryGetMap(args.Coordinates.MapId, out var mapUid))
            return;

        MaterializeMoonlightVehicleExitCell(mapUid.Value, args.Coordinates.Position);
        if (_moonlightZMapQuery.TryComp(mapUid, out var zMap) &&
            _moonlightZLevels.TryMapDown((mapUid.Value, zMap), out var below))
        {
            MaterializeMoonlightVehicleExitCell(below.Owner, args.Coordinates.Position);
        }
    }

    private void MaterializeMoonlightVehicleExitCell(EntityUid mapUid, Vector2 worldPos)
    {
        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        if (TryMaterialize(mapUid))
            return;

        if (_mapSystem.TryFindGridAt(mapUid, worldPos, out var containingGridUid, out _) &&
            TryMaterialize(containingGridUid))
        {
            return;
        }

        foreach (var candidate in _mapSystem.GetAllGrids(map.MapId))
        {
            if (TryMaterialize(candidate.Owner))
                return;
        }

        bool TryMaterialize(EntityUid gridUid)
        {
            if (!_biomeQuery.TryComp(gridUid, out var biome) ||
                !biome.Enabled ||
                !_moonlightStreamingQuery.TryComp(gridUid, out var streaming) ||
                !TryComp<MapGridComponent>(gridUid, out var grid))
            {
                return false;
            }

            var tile = _mapSystem.TileIndicesFor(
                gridUid,
                grid,
                new MapCoordinates(worldPos, map.MapId));
            MaterializeMoonlightBiomeCell(biome, gridUid, grid, streaming, tile);
            return true;
        }
    }

    private void AddMoonlightAdjacentLandingChunks(EntityUid viewer, TransformComponent xform, Vector2 worldPos)
    {
        if (xform.MapUid is not { } mapUid ||
            !_moonlightZMapQuery.TryComp(mapUid, out var zMap) ||
            !_moonlightZPhysicsQuery.TryComp(viewer, out var zPhysics) ||
            zPhysics.Disabled)
        {
            return;
        }

        var hasBelow = _moonlightZLevels.TryMapDown((mapUid, zMap), out var below);
        var hasAbove = _moonlightZLevels.TryMapUp((mapUid, zMap), out var above);
        if (!hasBelow && !hasAbove)
            return;

        var hasCurrentGrid = TryGetMoonlightViewerGrid(
            xform,
            worldPos,
            out var currentGridUid,
            out var currentGrid,
            out var currentTile);

        if (hasBelow)
        {
            AddMoonlightAdjacentPrefetchChunks(below.Owner, worldPos);
            var hasCurrentFloor = hasCurrentGrid &&
                                  MoonlightCurrentCellHasFloor(currentGridUid, currentGrid!, currentTile);
            if (!hasCurrentFloor || zPhysics.Velocity < 0f || zPhysics.LocalPosition < 0f)
                AddMoonlightLandingChunk(below.Owner, worldPos);
        }

        if (!hasAbove)
            return;

        var upper = above;
        for (var i = 0; i < MoonlightSharedZLevelsSystem.MaxZLevelsAboveRendering; i++)
        {
            AddMoonlightAdjacentPrefetchChunks(upper.Owner, worldPos);
            if (i == 0 &&
                (zPhysics.Velocity > 0f ||
                 zPhysics.LocalPosition > 0f ||
                 hasCurrentGrid && MoonlightCurrentCellHasHighGround(currentGridUid, currentGrid!, currentTile)))
            {
                AddMoonlightLandingChunk(upper.Owner, worldPos);
            }

            if (!_moonlightZLevels.TryMapUp(upper.AsNullable(), out var nextUpper))
                break;

            upper = nextUpper;
        }
    }

    private void CollectMoonlightVehicleRequests(EntityUid viewer, bool collectExitSafety = true)
    {
        if (HasComp<GhostComponent>(viewer) ||
            !_moonlightVehicles.TryResolveControlledVehicle(viewer, out var vehicle) ||
            !_moonlightHandledVehicleAnchors.Add(vehicle) ||
            !_xformQuery.TryGetComponent(vehicle, out var vehicleXform) ||
            vehicleXform.MapUid is not { } mapUid ||
            !_moonlightZMapQuery.TryComp(mapUid, out var zMap))
        {
            return;
        }

        var vehiclePos = _transform.GetWorldPosition(vehicleXform);
        CollectMoonlightPlanetSurfaceRequests((mapUid, zMap), vehiclePos, MoonlightBiomeViewerScale(vehicle));
        if (!collectExitSafety)
            return;

        var hasBelow = _moonlightZLevels.TryMapDown((mapUid, zMap), out var below);
        if (hasBelow)
            AddMoonlightAdjacentPrefetchChunks(below.Owner, vehiclePos);
        if (_moonlightZLevels.TryMapUp((mapUid, zMap), out var above))
        {
            for (var i = 0; i < MoonlightSharedZLevelsSystem.MaxZLevelsAboveRendering; i++)
            {
                AddMoonlightAdjacentPrefetchChunks(above.Owner, vehiclePos);
                if (!_moonlightZLevels.TryMapUp(above.AsNullable(), out var nextAbove))
                    break;

                above = nextAbove;
            }
        }

        _moonlightVehicles.GetExteriorExitCoordinates(vehicle, _moonlightVehicleExitCoordinates);
        foreach (var exit in _moonlightVehicleExitCoordinates)
        {
            if (exit.MapId != vehicleXform.MapID)
                continue;

            AddMoonlightLandingChunk(mapUid, exit.Position);
            if (hasBelow)
                AddMoonlightLandingChunk(below.Owner, exit.Position);
        }
    }

    private void CollectMoonlightPlanetSurfaceRequests(TransformComponent xform, Vector2 worldPos, float pvsScale)
    {
        if (xform.MapUid is { } mapUid && _moonlightZMapQuery.TryComp(mapUid, out var zMap))
            CollectMoonlightPlanetSurfaceRequests((mapUid, zMap), worldPos, pvsScale);
    }

    private void CollectMoonlightPlanetSurfaceRequests(Entity<MoonlightZMapComponent> source, Vector2 worldPos, float pvsScale)
    {
        if (source.Comp.Depth <= 0 ||
            !_moonlightZLevels.TryMapOffset(source.AsNullable(), -source.Comp.Depth, out var surface) ||
            !TryGetMoonlightMapBiome(surface, worldPos, out var gridUid, out var biome, out var grid) ||
            !biome.Enabled ||
            !_activeChunks.ContainsKey(biome))
        {
            return;
        }

        AddMoonlightBiomeViewChunks(gridUid, grid, biome, worldPos, pvsScale);
    }

    private void AddMoonlightAdjacentPrefetchChunks(EntityUid mapUid, Vector2 worldPos)
    {
        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        if (TryAdd(mapUid))
            return;

        if (_mapSystem.TryFindGridAt(mapUid, worldPos, out var containingGridUid, out _) &&
            TryAdd(containingGridUid))
        {
            return;
        }

        foreach (var grid in _mapSystem.GetAllGrids(map.MapId))
        {
            if (TryAdd(grid.Owner))
                return;
        }

        bool TryAdd(EntityUid gridUid)
        {
            if (!_biomeQuery.TryComp(gridUid, out var biome) ||
                !_moonlightStreamingQuery.TryComp(gridUid, out var streaming) ||
                !TryComp<MapGridComponent>(gridUid, out var grid) ||
                !_activeChunks.TryGetValue(biome, out var active))
            {
                return false;
            }

            var radius = Math.Clamp(streaming.AdjacentLevelPrefetchRadius, 0, ChunkSize / 2);
            if (radius == 0)
                return true;

            IncludeMoonlightStreamingBudget(streaming);
            var tile = _mapSystem.TileIndicesFor(
                gridUid,
                grid,
                new MapCoordinates(worldPos, map.MapId));
            var center = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
            if (!streaming.ViewerCenters.Contains(center))
                streaming.ViewerCenters.Add(center);

            var extent = new Vector2i(radius, radius);
            var firstChunk = SharedMapSystem.GetChunkIndices(tile - extent, ChunkSize);
            var lastChunk = SharedMapSystem.GetChunkIndices(tile + extent, ChunkSize);
            for (var x = firstChunk.X; x <= lastChunk.X; x++)
            for (var y = firstChunk.Y; y <= lastChunk.Y; y++)
            {
                var chunk = new Vector2i(x, y) * ChunkSize;
                if (active.Add(chunk))
                    streaming.AdjacentPrefetchChunks.Add(chunk);
            }

            return true;
        }
    }

    private bool TryGetMoonlightViewerGrid(
        TransformComponent xform,
        Vector2 worldPos,
        out EntityUid gridUid,
        [NotNullWhen(true)] out MapGridComponent? grid,
        out Vector2i tile)
    {
        if (xform.GridUid is { } attachedGrid && TryComp(attachedGrid, out grid))
        {
            gridUid = attachedGrid;
            tile = _mapSystem.WorldToTile(gridUid, grid, worldPos);
            return true;
        }

        if (xform.MapUid is { } mapUid && TryComp(mapUid, out grid))
        {
            gridUid = mapUid;
            tile = _mapSystem.WorldToTile(gridUid, grid, worldPos);
            return true;
        }

        if (xform.MapUid is { } fallbackMap &&
            _mapSystem.TryFindGridAt(fallbackMap, worldPos, out gridUid, out grid))
        {
            tile = _mapSystem.WorldToTile(gridUid, grid, worldPos);
            return true;
        }

        gridUid = default;
        grid = null;
        tile = default;
        return false;
    }

    private bool MoonlightCurrentCellHasFloor(EntityUid gridUid, MapGridComponent grid, Vector2i tile)
    {
        if (_mapSystem.TryGetTileRef(gridUid, grid, tile, out var tileRef) && !tileRef.Tile.IsEmpty)
            return true;

        return _biomeQuery.TryComp(gridUid, out var biome) && HasProceduralFloor(gridUid, grid, biome, tile);
    }

    internal bool CanLoadBiome(EntityUid viewer) => CanLoad(viewer);

    /// <summary>
    /// Tests whether the cell blocks a view from the level below, including predicted terrain.
    /// </summary>
    public bool MoonlightIsTileOpaque(EntityUid mapUid, Vector2 worldPos)
    {
        if (_mapSystem.TryFindGridAt(mapUid, worldPos, out var containingGridUid, out var containingGrid) &&
            MoonlightIsTileOpaque((containingGridUid, containingGrid), worldPos))
        {
            return true;
        }

        if (containingGridUid != mapUid && TryComp<MapGridComponent>(mapUid, out var mapGrid) &&
            MoonlightIsTileOpaque((mapUid, mapGrid), worldPos))
        {
            return true;
        }

        // A separate biome grid can extend past the bounds of its currently loaded tiles.
        if (!_moonlightBiomeGridsByMap.TryGetValue(mapUid, out var terrainGrids))
            return false;

        foreach (var gridUid in terrainGrids)
        {
            if (gridUid != containingGridUid && TryComp<MapGridComponent>(gridUid, out var grid) &&
                MoonlightIsTileOpaque((gridUid, grid), worldPos))
            {
                return true;
            }
        }

        return false;
    }

    private bool MoonlightIsTileOpaque(Entity<MapGridComponent> grid, Vector2 worldPos)
    {
        var tile = _mapSystem.WorldToTile(grid, grid.Comp, worldPos);
        if (_mapSystem.TryGetTileRef(grid, grid.Comp, tile, out var tileRef) && !tileRef.Tile.IsEmpty)
            return !MoonlightZLevelOpeningCache.IsOpeningTile(tileRef.Tile, TileDefManager);

        return TryGetMoonlightProceduralTile(grid, tile, out var predicted) &&
               !MoonlightZLevelOpeningCache.IsOpeningTile(predicted.Value, TileDefManager);
    }

    private bool MoonlightCurrentCellHasHighGround(EntityUid gridUid, MapGridComponent grid, Vector2i tile)
    {
        var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, tile);
        while (anchored.MoveNext(out var uid))
        {
            if (_moonlightHighGroundQuery.HasComp(uid.Value))
                return true;
        }

        return false;
    }

    private void AddMoonlightLandingChunk(EntityUid mapUid, Vector2 worldPos)
    {
        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        if (TryAdd(mapUid))
            return;

        if (_mapSystem.TryFindGridAt(mapUid, worldPos, out var containingGridUid, out _) &&
            TryAdd(containingGridUid))
        {
            return;
        }

        foreach (var grid in _mapSystem.GetAllGrids(map.MapId))
        {
            if (TryAdd(grid.Owner))
                return;
        }

        bool TryAdd(EntityUid gridUid)
        {
            if (!_biomeQuery.TryComp(gridUid, out var biome) ||
                !_moonlightStreamingQuery.TryComp(gridUid, out var streaming) ||
                !TryComp<MapGridComponent>(gridUid, out var grid) ||
                !_activeChunks.TryGetValue(biome, out var active))
            {
                return false;
            }

            var tile = _mapSystem.TileIndicesFor(
                gridUid,
                grid,
                new MapCoordinates(worldPos, map.MapId));
            var chunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
            streaming.LandingChunks.Add(chunk);
            streaming.ViewerCells.Add(tile);
            return true;
        }
    }

    private bool TryGetMoonlightBiomeViewerPosition(
        EntityUid? attached,
        EntityUid viewer,
        TransformComponent xform,
        out Vector2 position,
        out EntityUid? zEyeSourceMap)
    {
        zEyeSourceMap = null;
        if (attached is { } owner && _moonlightZLevels.IsViewerEye(owner, viewer, out var previousViewMap))
        {
            var view = _moonlightZLevels.GetViewedPosition(owner);
            if (view.Map != previousViewMap)
            {
                position = default;
                return false;
            }

            zEyeSourceMap = view.Map;
            position = view.Position + GetMoonlightBiomeEyeOffset(viewer);
            return true;
        }

        position = _transform.GetWorldPosition(xform) + GetMoonlightBiomeEyeOffset(viewer);
        return true;
    }

    private Vector2 GetMoonlightBiomeEyeOffset(EntityUid viewer) =>
        _eyeQuery.TryComp(viewer, out var eye) ? eye.Offset : Vector2.Zero;

    private float MoonlightBiomeViewerScale(EntityUid viewer)
    {
        return _eyeQuery.TryComp(viewer, out var eye) ? MathF.Max(eye.PvsScale, 0.1f) : 1f;
    }

    /// <summary>
    /// Lower Z-eyes are useful only through transparent/open tiles. Wait until each intervening
    /// procedural level has finished its own PVS range, then mirror the client's opening test.
    /// This prevents an opaque surface from generating a complete hidden -Z1 range (and, with a
    /// larger render setting, all deeper ranges) while retaining exact fall landing cells.
    /// </summary>
    private bool MoonlightTryGetViewerRange(
        EntityUid? zEyeSourceMap,
        EntityUid viewer,
        TransformComponent viewerXform,
        Vector2 worldPos,
        float pvsScale,
        out Box2? worldOpeningClip)
    {
        var range = _moonlightLoadRange * MathF.Max(pvsScale, 0.1f);
        worldOpeningClip = null;
        if (zEyeSourceMap is not { } sourceMap ||
            viewerXform.MapUid is not { } viewerMap ||
            !_moonlightZMapQuery.TryComp(sourceMap, out var sourceZ) ||
            !_moonlightZMapQuery.TryComp(viewerMap, out var viewerZ) ||
            viewerZ.Depth >= sourceZ.Depth)
        {
            return true;
        }

        var levelsToCheck = sourceZ.Depth - viewerZ.Depth;
        for (var offset = 0; offset < levelsToCheck; offset++)
        {
            EntityUid openingMap;
            if (offset == 0)
            {
                openingMap = sourceMap;
            }
            else if (!_moonlightZLevels.TryMapOffset((sourceMap, sourceZ), -offset, out var intermediate))
            {
                return false;
            }
            else
            {
                openingMap = intermediate.Owner;
            }

            if (TryGetMoonlightMapBiome(
                    openingMap,
                    worldPos,
                    out var openingGridUid,
                    out var openingBiome,
                    out var openingGrid))
            {
                var requiredLocalBounds = GetLocalBiomeViewBounds(
                    openingGridUid,
                    openingGrid,
                    worldPos,
                    pvsScale,
                    worldOpeningClip);
                if (requiredLocalBounds.Width <= 0f || requiredLocalBounds.Height <= 0f)
                    return false;

                Box2 openingBounds;
                using (_moonlightProfiler.Value("MoonlightBiome.OpeningSlice"))
                {
                    if (!TryGetMoonlightOpeningWorldBoundsState(
                            openingGridUid,
                            openingBiome,
                            openingGrid,
                            requiredLocalBounds,
                            out openingBounds,
                            out var pending))
                    {
                        if (pending)
                            CacheMoonlightPendingZLevel(viewer);
                        else
                            _moonlightPendingOpeningCacheRefreshes.Remove(viewer);
                        return false;
                    }

                    _moonlightPendingOpeningCacheRefreshes.Remove(viewer);
                }

                var nextClip = openingBounds.Enlarged(3f);
                worldOpeningClip = worldOpeningClip is { } existingClip
                    ? existingClip.Intersect(nextClip)
                    : nextClip;
                if (worldOpeningClip.Value.Width <= 0f || worldOpeningClip.Value.Height <= 0f)
                    return false;
                continue;
            }

            var mapId = Transform(openingMap).MapID;
            var requiredWorldBounds = new Box2(-range, -range, range, range).Translated(worldPos);
            if (worldOpeningClip is { } existingWorldClip)
                requiredWorldBounds = requiredWorldBounds.Intersect(existingWorldClip);
            if (requiredWorldBounds.Width <= 0f || requiredWorldBounds.Height <= 0f)
                return false;

            _moonlightOpeningBounds.Clear();
            if (!_moonlightOpeningCache.TryFindOpeningBounds(
                    mapId,
                    requiredWorldBounds,
                    _moonlightOpeningBounds,
                    out var combinedOpeningBounds,
                    maxOpeningBounds: 4096,
                    exactOpeningBounds: true,
                    _moonlightOpeningGrids,
                    _mapSystem,
                    _transform,
                    TileDefManager))
            {
                if (_moonlightOpeningGrids.Count == 0)
                    continue;

                return false;
            }

            var nextWorldClip = combinedOpeningBounds.Enlarged(3f);
            worldOpeningClip = worldOpeningClip is { } previousWorldClip
                ? previousWorldClip.Intersect(nextWorldClip)
                : nextWorldClip;
            if (worldOpeningClip.Value.Width <= 0f || worldOpeningClip.Value.Height <= 0f)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Retains the generated chunks viewed by an eye that is about to be unsubscribed.
    /// Returning before the deadline cancels this range's pending unloads.
    /// </summary>
    public void CacheMoonlightZLevel(EntityUid eye)
    {
        _moonlightPendingOpeningCacheRefreshes.Remove(eye);
        CacheMoonlightZLevelInternal(eye);
    }

    private void CacheMoonlightPendingZLevel(EntityUid eye)
    {
        if (_moonlightPendingOpeningCacheRefreshes.TryGetValue(eye, out var refresh) &&
            refresh > _moonlightTiming.CurTime)
        {
            return;
        }

        var duration = CacheMoonlightZLevelInternal(eye);
        if (duration is not { } cacheDuration || cacheDuration <= TimeSpan.Zero)
        {
            _moonlightPendingOpeningCacheRefreshes.Remove(eye);
            return;
        }

        var interval = TimeSpan.FromTicks(Math.Max(1L, cacheDuration.Ticks / 2L));
        if (interval > TimeSpan.FromSeconds(1))
            interval = TimeSpan.FromSeconds(1);
        var minimumTicks = Math.Max(1L, interval.Ticks / 2L);
        var jitterTicks = interval.Ticks - minimumTicks;
        var hash = unchecked((uint) eye.Id * 2654435761U);
        var staggerTicks = jitterTicks == 0L ? 0L : hash % (ulong) (jitterTicks + 1L);
        _moonlightPendingOpeningCacheRefreshes[eye] =
            _moonlightTiming.CurTime + TimeSpan.FromTicks(minimumTicks + (long) staggerTicks);
    }

    private TimeSpan? CacheMoonlightZLevelInternal(EntityUid eye)
    {
        if (!_xformQuery.TryComp(eye, out var eyeXform) || eyeXform.MapUid is not { } mapUid)
            return null;

        var worldPos = _transform.GetWorldPosition(eyeXform) + GetMoonlightBiomeEyeOffset(eye);
        if (!TryGetMoonlightMapBiome(
                mapUid,
                worldPos,
                out var gridUid,
                out var biome,
                out var grid) ||
            !_moonlightStreamingQuery.TryComp(gridUid, out var streaming))
        {
            return null;
        }

        PruneMoonlightZLevelCache(streaming);
        var maxChunks = Math.Clamp(streaming.MaxZLevelCachedChunks, 0, MaxMoonlightZLevelCachedChunks);
        if (maxChunks == 0)
            return TimeSpan.Zero;

        var duration = streaming.ZLevelCacheDuration < TimeSpan.Zero
            ? TimeSpan.Zero
            : streaming.ZLevelCacheDuration;
        if (duration <= TimeSpan.Zero)
            return duration;
        var deadline = _moonlightTiming.CurTime + duration;
        var bounds = GetLocalBiomeViewBounds(
            gridUid,
            grid,
            worldPos,
            MoonlightBiomeViewerScale(eye));
        var chunks = new ChunkIndicesEnumerator(bounds, ChunkSize);
        _moonlightZCacheBatch.Clear();
        while (chunks.MoveNext(out var chunkIndices))
        {
            if (_moonlightZCacheBatch.Count >= maxChunks)
                break;

            var chunk = chunkIndices.Value * ChunkSize;
            if (!biome.LoadedChunks.Contains(chunk) &&
                !streaming.PartialLoads.ContainsKey(chunk) &&
                !streaming.PartialUnloads.ContainsKey(chunk))
            {
                continue;
            }

            if (!streaming.CachedZChunks.ContainsKey(chunk) &&
                streaming.CachedZChunks.Count >= maxChunks &&
                !TryEvictMoonlightZLevelCache(streaming, _moonlightZCacheBatch))
            {
                break;
            }

            streaming.CachedZChunks[chunk] = deadline;
            streaming.CachedAdjacentPrefetchChunks.Remove(chunk);
            _moonlightZCacheBatch.Add(chunk);
            if (streaming.PendingUnloads.ContainsKey(chunk))
            {
                var ordinaryDeadline = GetMoonlightOrdinaryUnloadDeadline(streaming);
                streaming.PendingUnloads[chunk] = ordinaryDeadline > deadline ? ordinaryDeadline : deadline;
            }
            if (streaming.PartialUnloads.TryGetValue(chunk, out var partial))
                partial.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
        }

        _moonlightZCacheBatch.Clear();
        return duration;
    }

    private void CacheMoonlightDepartedAdjacentPrefetchChunks(
        BiomeComponent biome,
        HashSet<Vector2i> active,
        MoonlightBiomeStreamingComponent streaming)
    {
        if (streaming.PreviousAdjacentPrefetchChunks.Count == 0)
            return;

        var totalMax = Math.Clamp(streaming.MaxZLevelCachedChunks, 0, MaxMoonlightZLevelCachedChunks);
        var maxChunks = Math.Min(
            Math.Clamp(streaming.MaxAdjacentPrefetchCachedChunks, 0, MaxMoonlightZLevelCachedChunks),
            totalMax);
        if (maxChunks == 0 || streaming.AdjacentPrefetchCacheDuration <= TimeSpan.Zero)
            return;

        var deadline = _moonlightTiming.CurTime + streaming.AdjacentPrefetchCacheDuration;
        _moonlightZCacheBatch.Clear();
        foreach (var chunk in streaming.PreviousAdjacentPrefetchChunks)
        {
            if (streaming.AdjacentPrefetchChunks.Contains(chunk) ||
                streaming.LandingChunks.Contains(chunk) ||
                active.Contains(chunk) ||
                !biome.LoadedChunks.Contains(chunk) &&
                !streaming.PartialLoads.ContainsKey(chunk) &&
                !streaming.PartialUnloads.ContainsKey(chunk))
            {
                continue;
            }

            if (streaming.CachedZChunks.ContainsKey(chunk) &&
                !streaming.CachedAdjacentPrefetchChunks.Contains(chunk))
            {
                continue;
            }

            var needsEntry = !streaming.CachedZChunks.ContainsKey(chunk);
            while (needsEntry &&
                   (streaming.CachedAdjacentPrefetchChunks.Count >= maxChunks ||
                    streaming.CachedZChunks.Count >= totalMax))
            {
                if (!TryEvictMoonlightAdjacentPrefetchCache(streaming, _moonlightZCacheBatch))
                    break;
            }

            if (needsEntry &&
                (streaming.CachedAdjacentPrefetchChunks.Count >= maxChunks ||
                 streaming.CachedZChunks.Count >= totalMax))
                continue;

            streaming.CachedZChunks[chunk] = deadline;
            streaming.CachedAdjacentPrefetchChunks.Add(chunk);
            _moonlightZCacheBatch.Add(chunk);
            if (streaming.PendingUnloads.TryGetValue(chunk, out var pending) && pending < deadline)
                streaming.PendingUnloads[chunk] = deadline;
            if (streaming.PartialUnloads.TryGetValue(chunk, out var partial))
                partial.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
        }

        _moonlightZCacheBatch.Clear();
    }

    private bool TryEvictMoonlightAdjacentPrefetchCache(
        MoonlightBiomeStreamingComponent streaming,
        HashSet<Vector2i> retained)
    {
        var found = false;
        var oldestChunk = default(Vector2i);
        var oldestDeadline = TimeSpan.MaxValue;
        foreach (var chunk in streaming.CachedAdjacentPrefetchChunks)
        {
            if (retained.Contains(chunk) ||
                !streaming.CachedZChunks.TryGetValue(chunk, out var deadline) ||
                found && (deadline > oldestDeadline ||
                          deadline == oldestDeadline && CompareMoonlightChunks(chunk, oldestChunk) >= 0))
            {
                continue;
            }

            found = true;
            oldestChunk = chunk;
            oldestDeadline = deadline;
        }

        if (!found)
            return false;

        RemoveMoonlightZLevelCache(streaming, oldestChunk);
        return true;
    }

    private TimeSpan GetMoonlightUnloadDeadline(MoonlightBiomeStreamingComponent streaming, Vector2i chunk)
    {
        var deadline = GetMoonlightOrdinaryUnloadDeadline(streaming);
        return streaming.CachedZChunks.TryGetValue(chunk, out var cached) && cached > deadline
            ? cached
            : deadline;
    }

    private TimeSpan GetMoonlightOrdinaryUnloadDeadline(MoonlightBiomeStreamingComponent streaming)
    {
        var delay = streaming.UnloadDelay < TimeSpan.Zero ? TimeSpan.Zero : streaming.UnloadDelay;
        return _moonlightTiming.CurTime + delay;
    }

    private void PruneMoonlightZLevelCache(MoonlightBiomeStreamingComponent streaming)
    {
        _moonlightStaleUnloadChunks.Clear();
        foreach (var (chunk, deadline) in streaming.CachedZChunks)
        {
            if (deadline <= _moonlightTiming.CurTime)
                _moonlightStaleUnloadChunks.Add(chunk);
        }

        foreach (var chunk in _moonlightStaleUnloadChunks)
            RemoveMoonlightZLevelCache(streaming, chunk);

        var maxAdjacent = streaming.AdjacentPrefetchCacheDuration <= TimeSpan.Zero
            ? 0
            : Math.Min(
                Math.Clamp(streaming.MaxAdjacentPrefetchCachedChunks, 0, MaxMoonlightZLevelCachedChunks),
                Math.Clamp(streaming.MaxZLevelCachedChunks, 0, MaxMoonlightZLevelCachedChunks));
        _moonlightZCacheBatch.Clear();
        while (streaming.CachedAdjacentPrefetchChunks.Count > maxAdjacent &&
               TryEvictMoonlightAdjacentPrefetchCache(streaming, _moonlightZCacheBatch))
        {
        }
        _moonlightZCacheBatch.Clear();
        TrimMoonlightZLevelCache(streaming);
    }

    private void TrimMoonlightZLevelCache(MoonlightBiomeStreamingComponent streaming)
    {
        var maxChunks = Math.Clamp(streaming.MaxZLevelCachedChunks, 0, MaxMoonlightZLevelCachedChunks);
        while (streaming.CachedZChunks.Count > maxChunks)
        {
            if (!TryEvictMoonlightZLevelCache(streaming))
                break;
        }

        TrimMoonlightDictionary(streaming.CachedZChunks, maxChunks);
    }

    private bool TryEvictMoonlightZLevelCache(
        MoonlightBiomeStreamingComponent streaming,
        HashSet<Vector2i>? retained = null)
    {
        var found = false;
        var oldestChunk = default(Vector2i);
        var oldestDeadline = TimeSpan.MaxValue;
        foreach (var (chunk, deadline) in streaming.CachedZChunks)
        {
            if (retained?.Contains(chunk) == true ||
                found && (deadline > oldestDeadline ||
                          deadline == oldestDeadline && CompareMoonlightChunks(chunk, oldestChunk) >= 0))
            {
                continue;
            }

            found = true;
            oldestChunk = chunk;
            oldestDeadline = deadline;
        }

        if (!found)
            return false;

        RemoveMoonlightZLevelCache(streaming, oldestChunk);
        return true;
    }

    private void RemoveMoonlightZLevelCache(MoonlightBiomeStreamingComponent streaming, Vector2i chunk)
    {
        streaming.CachedAdjacentPrefetchChunks.Remove(chunk);
        if (!streaming.CachedZChunks.Remove(chunk, out var cacheDeadline) ||
            !streaming.PendingUnloads.TryGetValue(chunk, out var pending) ||
            pending != cacheDeadline)
        {
            return;
        }

        var ordinaryDeadline = GetMoonlightOrdinaryUnloadDeadline(streaming);
        if (pending > ordinaryDeadline)
            streaming.PendingUnloads[chunk] = ordinaryDeadline;
    }

    private static void TrimMoonlightDictionary<TKey, TValue>(
        Dictionary<TKey, TValue> dictionary,
        int minimumCapacity)
        where TKey : notnull
    {
        var capacity = dictionary.EnsureCapacity(0);
        var target = Math.Max(minimumCapacity, dictionary.Count);
        if (capacity <= Math.Max(4L, (long) target * 8L))
            return;

        if (target == 0)
            dictionary.TrimExcess();
        else
            dictionary.TrimExcess(target);
    }

    private bool TryGetMoonlightMapBiome(
        EntityUid mapUid,
        Vector2 worldPos,
        out EntityUid gridUid,
        [NotNullWhen(true)] out BiomeComponent? biome,
        [NotNullWhen(true)] out MapGridComponent? grid)
    {
        if (_biomeQuery.TryComp(mapUid, out biome) &&
            TryComp<MapGridComponent>(mapUid, out grid))
        {
            gridUid = mapUid;
            return true;
        }

        if (_mapSystem.TryFindGridAt(mapUid, worldPos, out var containingGridUid, out var containingGrid) &&
            _biomeQuery.TryComp(containingGridUid, out biome))
        {
            gridUid = containingGridUid;
            grid = containingGrid;
            return true;
        }

        if (TryComp<MapComponent>(mapUid, out var map))
        {
            foreach (var candidateGrid in _mapSystem.GetAllGrids(map.MapId))
            {
                if (_biomeQuery.TryComp(candidateGrid.Owner, out biome))
                {
                    gridUid = candidateGrid.Owner;
                    grid = candidateGrid.Comp;
                    return true;
                }
            }
        }

        gridUid = default;
        biome = null;
        grid = null;
        return false;
    }

    private bool TryGetActiveBiome(
        TransformComponent xform,
        Vector2 worldPos,
        out EntityUid gridUid,
        [NotNullWhen(true)] out BiomeComponent? biome,
        [NotNullWhen(true)] out MapGridComponent? grid)
    {
        if (xform.MapUid is { } mapUid &&
            _biomeQuery.TryGetComponent(mapUid, out biome) &&
            TryComp<MapGridComponent>(mapUid, out grid))
        {
            gridUid = mapUid;
            return true;
        }

        if (xform.GridUid is { } parentGridUid &&
            _biomeQuery.TryGetComponent(parentGridUid, out biome) &&
            TryComp<MapGridComponent>(parentGridUid, out grid))
        {
            gridUid = parentGridUid;
            return true;
        }

        if (xform.MapUid is { } fallbackMap &&
            TryGetMoonlightMapBiome(fallbackMap, worldPos, out gridUid, out biome, out grid))
        {
            return true;
        }

        gridUid = default;
        biome = null;
        grid = null;
        return false;
    }

    private bool TryGetActiveBiome(TransformComponent xform, [NotNullWhen(true)] out BiomeComponent? biome)
    {
        return TryGetActiveBiome(xform, _transform.GetWorldPosition(xform), out _, out biome, out _);
    }

    /// <summary>
    /// Materializes the physical cells a body can occupy before the next physics solve. A fixed
    /// 3x3 square made a stationary player synchronously initialize nine wall entities; the hard
    /// fixture footprint plus a short relative-velocity sweep normally needs only one or two.
    /// </summary>
    private void AddMoonlightViewerSafetyCells(
        EntityUid viewerUid,
        TransformComponent viewerXform,
        EntityUid gridUid,
        MapGridComponent grid,
        MoonlightBiomeStreamingComponent streaming,
        Vector2i tile)
    {
        var safetyRadius = Math.Clamp(streaming.ViewerSafetyRadius, 0, 2);
        if (!_physicsQuery.TryComp(viewerUid, out var body) ||
            !_fixturesQuery.TryComp(viewerUid, out var fixtures))
        {
            AddFallback();
            return;
        }

        var relativeTransform = _physics.GetRelativePhysicsTransform(
            (viewerUid, viewerXform),
            (gridUid, (TransformComponent?) null));
        var foundHardFixture = false;
        var bounds = Box2.Empty;
        var fixtureRadius = 0f;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;

            for (var child = 0; child < fixture.Shape.ChildCount; child++)
            {
                var childBounds = fixture.Shape.ComputeAABB(relativeTransform, child);
                if (!childBounds.IsValid() || childBounds.HasNan())
                {
                    AddFallback();
                    return;
                }

                bounds = foundHardFixture ? bounds.Union(childBounds) : childBounds;
                foundHardFixture = true;
                fixtureRadius = MathF.Max(fixtureRadius, Vector2.Distance(relativeTransform.Position, childBounds.BottomLeft));
                fixtureRadius = MathF.Max(fixtureRadius, Vector2.Distance(relativeTransform.Position, childBounds.BottomRight));
                fixtureRadius = MathF.Max(fixtureRadius, Vector2.Distance(relativeTransform.Position, childBounds.TopLeft));
                fixtureRadius = MathF.Max(fixtureRadius, Vector2.Distance(relativeTransform.Position, childBounds.TopRight));
            }
        }

        if (!foundHardFixture)
        {
            AddFallback();
            return;
        }

        var predictionSeconds = (float) _moonlightTiming.TickPeriod.TotalSeconds *
                                Math.Clamp(streaming.ViewerPredictionTicks, 0, 4);
        var viewerVelocity = _physics.GetMapLinearVelocity(viewerUid, body, viewerXform);
        var gridVelocity = _physics.GetMapLinearVelocity(
            new EntityCoordinates(gridUid, relativeTransform.Position));
        var localVelocity = Vector2.TransformNormal(
            viewerVelocity - gridVelocity,
            _transform.GetInvWorldMatrix(gridUid));
        bounds = bounds.Union(bounds.Translated(localVelocity * predictionSeconds));

        var relativeAngularVelocity = _physics.GetMapAngularVelocity(viewerUid, body, viewerXform) -
                                      _physics.GetMapAngularVelocity(gridUid);
        var rotationMargin = fixtureRadius * MathF.Abs(relativeAngularVelocity) * predictionSeconds;
        var numericAndAccelerationMargin = Math.Clamp(streaming.ViewerSafetyMargin, 0f, grid.TileSize);
        bounds = bounds.Enlarged(rotationMargin + numericAndAccelerationMargin);

        const float tileEdgeEpsilon = 0.0001f;
        var firstX = (int) MathF.Floor((bounds.Left - tileEdgeEpsilon) / grid.TileSize);
        var firstY = (int) MathF.Floor((bounds.Bottom - tileEdgeEpsilon) / grid.TileSize);
        var lastX = (int) MathF.Ceiling((bounds.Right + tileEdgeEpsilon) / grid.TileSize) - 1;
        var lastY = (int) MathF.Ceiling((bounds.Top + tileEdgeEpsilon) / grid.TileSize) - 1;

        firstX = Math.Clamp(firstX, tile.X - safetyRadius, tile.X + safetyRadius);
        firstY = Math.Clamp(firstY, tile.Y - safetyRadius, tile.Y + safetyRadius);
        lastX = Math.Clamp(lastX, tile.X - safetyRadius, tile.X + safetyRadius);
        lastY = Math.Clamp(lastY, tile.Y - safetyRadius, tile.Y + safetyRadius);
        streaming.ViewerCells.Add(tile);
        for (var x = firstX; x <= lastX; x++)
        for (var y = firstY; y <= lastY; y++)
            streaming.ViewerCells.Add(new Vector2i(x, y));
        return;

        void AddFallback()
        {
            for (var x = -safetyRadius; x <= safetyRadius; x++)
            for (var y = -safetyRadius; y <= safetyRadius; y++)
                streaming.ViewerCells.Add(tile + new Vector2i(x, y));
        }
    }
}
