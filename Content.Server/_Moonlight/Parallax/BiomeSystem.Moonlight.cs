using System.Numerics;
using Content.Server._Moonlight.Station;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.Vehicles;
using Content.Shared.Interaction;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.Parallax.Biomes;
using Robust.Server.Player;
using Robust.Shared;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Profiling;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;
using Stopwatch = System.Diagnostics.Stopwatch;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

/// <summary>
/// Streams planetary terrain and keeps physical landing cells available across Z-levels.
/// </summary>
public sealed partial class BiomeSystem
{
    [Dependency] private EntityQuery<MoonlightBiomeStreamingComponent> _moonlightStreamingQuery = default!;
    [Dependency] private IGameTiming _moonlightTiming = default!;
    [Dependency] private ProfManager _moonlightProfiler = default!;

    private readonly List<(EntityUid GridUid, BiomeComponent Biome, MapGridComponent Grid, MoonlightBiomeStreamingComponent Streaming)> _moonlightStreamingBiomes = new();
    private readonly List<(ICommonSession Session, EntityUid Viewer, TransformComponent AttachedXform)> _moonlightViewRequests = new();
    private readonly HashSet<EntityUid> _moonlightForegroundStreamingBiomes = new();
    private float _moonlightLoadRange = DefaultLoadRange;
    private const int MaxMoonlightBackgroundChunksPerTick = 64;
    private const int MoonlightChunkCells = ChunkSize * ChunkSize;
    private const int MaxMoonlightBackgroundEntitySpawnsPerTick = MoonlightChunkCells;
    private const int MaxMoonlightUnloadEntitiesPerTick = MoonlightChunkCells * 16;
    private const int MaxMoonlightForcedUnloadOperationsPerTick = 8;
    private long _moonlightStreamingWorkStarted;
    private TimeSpan _moonlightStreamingWorkBudget;
    private bool _moonlightStreamingBudgetConfigured;
    private int _moonlightBackgroundEntitySpawns;
    private int _moonlightBackgroundEntitySpawnLimit;
    private int _moonlightUnloadEntitiesProcessed;
    private int _moonlightUnloadEntityLimit;
    private int _moonlightStreamingStartIndex;
    private int _moonlightViewRequestStartIndex;
    private bool _moonlightForcedProgressUsed;
    private bool _moonlightOpeningForcedProgressUsed;
    private int _moonlightForcedUnloadOperations;
    private bool _moonlightUnloadFirst;
    private readonly Dictionary<EntityUid, int> _moonlightBackgroundEntitySpawnsByGrid = new();

    private void InitializeMoonlightBiome()
    {
        Subs.CVar(_configManager, CVars.NetMaxUpdateRange, SetMoonlightLoadRange, true);
        Subs.CVar(_configManager, CVars.NetPvsPriorityRange, SetMoonlightLoadRange, true);
        UpdatesBefore.Add(typeof(MoonlightZLevelsSystem));
        UpdatesBefore.Add(typeof(Robust.Server.GameObjects.PhysicsSystem));
        SubscribeLocalEvent<BiomeComponent, ComponentStartup>(OnMoonlightBiomeStartup);
        SubscribeLocalEvent<BiomeComponent, ComponentShutdown>(OnMoonlightBiomeShutdown);
        SubscribeLocalEvent<BiomeComponent, EntParentChangedMessage>(OnMoonlightBiomeParentChanged);
        SubscribeLocalEvent<TileChangedEvent>(OnMoonlightTileChanged);
        SubscribeLocalEvent<GridRemovalEvent>(OnMoonlightOpeningGridRemoved);
        SubscribeLocalEvent<MoonlightVehiclePrepareExitEvent>(OnMoonlightVehiclePrepareExit);
        SubscribeLocalEvent<MoonlightBiomeAmbientMarkerComponent, PullStartedMessage>(OnMoonlightAmbientMarkerTouched);
        SubscribeLocalEvent<MoonlightBiomeAmbientMarkerComponent, InteractHandEvent>(OnMoonlightAmbientMarkerTouched);
        SubscribeLocalEvent<MoonlightBiomeAmbientMarkerComponent, InteractUsingEvent>(OnMoonlightAmbientMarkerTouched);
        EntityManager.EntityAdded += OnMoonlightBiomeEntityAdded;
    }

    public override void Shutdown()
    {
        EntityManager.EntityAdded -= OnMoonlightBiomeEntityAdded;
        base.Shutdown();
    }

    private void SetMoonlightLoadRange(float _)
    {
        _moonlightLoadRange = Math.Max(
            16f,
            Math.Max(
                _configManager.GetCVar(CVars.NetMaxUpdateRange),
                _configManager.GetCVar(CVars.NetPvsPriorityRange))) / 2f;
    }

    private void ClearMoonlightPrototypeCaches()
    {
        _moonlightOpeningCache.Clear();
    }

    private bool TryUpdateMoonlightBiomeStreaming(float frameTime)
    {
        var moonlightBiomes = EntityQueryEnumerator<MoonlightBiomeStreamingComponent>();
        if (!moonlightBiomes.MoveNext(out _, out _))
            return false;

        PrepareBiomeRequests();
        BeginMoonlightStreamingBudget();
        PrecollectMoonlightViewerStreamingBudgets();
        _moonlightStreamingWorkStarted = Stopwatch.GetTimestamp();
        CollectPhysicalViewerRequests();
        CollectSubscribedViewerRequests();
        UpdateVanillaBiomesAndQueueStreamingBiomes();
        ProcessMoonlightStreamingBiomes();
        ClearBiomeRequests();
        return true;
    }

    private void PrepareBiomeRequests()
    {
        var biomes = AllEntityQuery<BiomeComponent>();

        while (biomes.MoveNext(out var gridUid, out var biome))
        {
            if (biome.LifeStage < ComponentLifeStage.Running)
                continue;

            _activeChunks.Add(biome, _tilePool.Get());
            if (_moonlightStreamingQuery.TryComp(gridUid, out var streaming))
            {
                streaming.ViewerChunks.Clear();
                streaming.ViewerCells.Clear();
                streaming.LandingChunks.Clear();
                streaming.AdjacentPrefetchChunks.Clear();
                streaming.ViewerCenters.Clear();
                unchecked
                {
                    streaming.OpeningScanGeneration++;
                    if (streaming.OpeningScanGeneration == 0)
                        streaming.OpeningScanGeneration++;
                }
            }
            if (biome.MarkerLayers.Count > 0 || biome.ForcedMarkerLayers.Count > 0)
                _markerChunks.GetOrNew(biome);
        }
    }

    private void CollectPhysicalViewerRequests()
    {
        _moonlightViewRequests.Clear();

        foreach (var pSession in Filter.GetAllPlayers(_playerManager))
        {
            if (pSession.Status != SessionStatus.InGame)
                continue;

            if (!_xformQuery.TryGetComponent(pSession.AttachedEntity, out var attachedXform) ||
                !CanLoad(pSession.AttachedEntity.Value))
            {
                continue;
            }

            var attachedBodyPos = _transform.GetWorldPosition(attachedXform);
            var attachedWorldPos = MoonlightBiomeViewerPosition(
                pSession.AttachedEntity,
                pSession.AttachedEntity.Value,
                attachedXform);
            if (_handledEntities.Add(pSession.AttachedEntity.Value) &&
                TryGetActiveBiome(
                    attachedXform,
                    attachedBodyPos,
                    out var attachedGridUid,
                    out var attachedBiome,
                    out var attachedGrid) &&
                attachedBiome.Enabled)
            {
                AddChunksInRange(
                    attachedGridUid,
                    attachedGrid,
                    attachedBiome,
                    attachedWorldPos,
                    MoonlightBiomeViewerScale(pSession.AttachedEntity.Value),
                    physicalViewer: pSession.AttachedEntity.Value,
                    physicalViewerXform: attachedXform,
                    physicalWorldPos: attachedBodyPos);

                foreach (var layer in attachedBiome.MarkerLayers)
                {
                    var layerProto = ProtoManager.Index(layer);
                    AddMarkerChunksInRange(
                        attachedGridUid,
                        attachedGrid,
                        attachedBiome,
                        attachedWorldPos,
                        layerProto);
                }
            }

            AddMoonlightAdjacentLandingChunks(pSession.AttachedEntity.Value, attachedXform, attachedBodyPos);
            AddMoonlightVehicleExitSafety(pSession.AttachedEntity.Value);

            foreach (var viewer in pSession.ViewSubscriptions)
                _moonlightViewRequests.Add((pSession, viewer, attachedXform));
        }
    }

    private void CollectSubscribedViewerRequests()
    {
        var viewRequestCount = _moonlightViewRequests.Count;
        var viewRequestStart = viewRequestCount == 0
            ? 0
            : _moonlightViewRequestStartIndex % viewRequestCount;
        for (var i = 0; i < viewRequestCount; i++)
        {
            var (pSession, viewer, attachedXform) =
                _moonlightViewRequests[(viewRequestStart + i) % viewRequestCount];
            if (!_handledEntities.Add(viewer) ||
                !_xformQuery.TryGetComponent(viewer, out var viewerXform) ||
                !CanLoad(viewer))
            {
                continue;
            }

            var worldPos = MoonlightBiomeViewerPosition(pSession.AttachedEntity, viewer, viewerXform);
            if (!TryGetActiveBiome(
                    viewerXform,
                    worldPos,
                    out var viewerGridUid,
                    out var viewerBiome,
                    out var viewerGrid) ||
                !viewerBiome.Enabled)
            {
                continue;
            }

            var pvsScale = MoonlightBiomeViewerScale(viewer);
            if (!MoonlightTryGetViewerRange(
                    pSession.AttachedEntity,
                    viewer,
                    attachedXform,
                    viewerXform,
                    worldPos,
                    pvsScale,
                    out _))
            {
                continue;
            }

            var activeLocalBounds = AddChunksInRange(
                viewerGridUid,
                viewerGrid,
                viewerBiome,
                worldPos,
                pvsScale);

            foreach (var layer in viewerBiome.MarkerLayers)
            {
                var layerProto = ProtoManager.Index(layer);
                AddMarkerChunksInBounds(viewerBiome, activeLocalBounds, layerProto);
            }
        }

        if (viewRequestCount > 0)
            _moonlightViewRequestStartIndex = (viewRequestStart + 1) % viewRequestCount;
    }

    private void UpdateVanillaBiomesAndQueueStreamingBiomes()
    {
        var loadBiomes = AllEntityQuery<BiomeComponent, MapGridComponent>();
        _moonlightStreamingBiomes.Clear();

        while (loadBiomes.MoveNext(out var gridUid, out var biome, out var grid))
        {
            if (biome.LifeStage < ComponentLifeStage.Running)
                continue;

            if (!biome.Enabled)
                continue;

            if (_moonlightStreamingQuery.TryComp(gridUid, out var streaming))
            {
                PruneMoonlightOpeningScans(streaming);
                _moonlightStreamingBiomes.Add((gridUid, biome, grid, streaming));
                continue;
            }

            LoadChunks(biome, gridUid, grid, biome.Seed);
            UnloadChunks(biome, gridUid, grid, biome.Seed);
        }
    }

    private void ClearBiomeRequests()
    {
        _handledEntities.Clear();
        _moonlightHandledVehicleAnchors.Clear();
        _moonlightVehicleExitCoordinates.Clear();

        foreach (var tiles in _activeChunks.Values)
        {
            _tilePool.Return(tiles);
        }

        _activeChunks.Clear();
        _markerChunks.Clear();
    }

    private void BeginMoonlightStreamingBudget()
    {
        if (_moonlightTiming.CurTime >= _moonlightNextPendingOpeningCachePrune)
        {
            _moonlightNextPendingOpeningCachePrune = _moonlightTiming.CurTime + TimeSpan.FromSeconds(10);
            _moonlightStalePendingOpeningCacheViewers.Clear();
            foreach (var (viewer, refresh) in _moonlightPendingOpeningCacheRefreshes)
            {
                if (refresh <= _moonlightTiming.CurTime || !Exists(viewer))
                    _moonlightStalePendingOpeningCacheViewers.Add(viewer);
            }

            foreach (var viewer in _moonlightStalePendingOpeningCacheViewers)
                _moonlightPendingOpeningCacheRefreshes.Remove(viewer);
        }

        _moonlightStreamingWorkBudget = TimeSpan.Zero;
        _moonlightStreamingBudgetConfigured = false;
        _moonlightBackgroundEntitySpawns = 0;
        _moonlightBackgroundEntitySpawnsByGrid.Clear();
        _moonlightBackgroundEntitySpawnLimit = 1;
        _moonlightUnloadEntitiesProcessed = 0;
        _moonlightUnloadEntityLimit = 1;
        _moonlightStreamingWorkStarted = Stopwatch.GetTimestamp();
        _moonlightForcedProgressUsed = false;
        _moonlightOpeningForcedProgressUsed = false;
        _moonlightForcedUnloadOperations = 0;
    }

    private void IncludeMoonlightStreamingBudget(MoonlightBiomeStreamingComponent streaming)
    {
        var budget = streaming.WorkBudget < TimeSpan.Zero ? TimeSpan.Zero : streaming.WorkBudget;
        if (_moonlightStreamingBudgetConfigured && budget >= _moonlightStreamingWorkBudget)
            return;

        _moonlightStreamingWorkBudget = budget;
        _moonlightStreamingBudgetConfigured = true;
    }

    private void PrecollectMoonlightViewerStreamingBudgets()
    {
        foreach (var pSession in Filter.GetAllPlayers(_playerManager))
        {
            if (pSession.Status != SessionStatus.InGame ||
                !_xformQuery.TryGetComponent(pSession.AttachedEntity, out var attachedXform) ||
                !CanLoad(pSession.AttachedEntity.Value))
            {
                continue;
            }

            var attachedBodyPos = _transform.GetWorldPosition(attachedXform);
            if (TryGetActiveBiome(
                    attachedXform,
                    attachedBodyPos,
                    out var attachedGridUid,
                    out var attachedBiome,
                    out _) &&
                attachedBiome.Enabled &&
                _moonlightStreamingQuery.TryComp(attachedGridUid, out var attachedStreaming))
            {
                IncludeMoonlightStreamingBudget(attachedStreaming);
            }

            foreach (var viewer in pSession.ViewSubscriptions)
            {
                if (!_xformQuery.TryGetComponent(viewer, out var viewerXform) || !CanLoad(viewer))
                    continue;

                var worldPos = MoonlightBiomeViewerPosition(pSession.AttachedEntity, viewer, viewerXform);
                if (!TryGetActiveBiome(
                        viewerXform,
                        worldPos,
                        out var viewerGridUid,
                        out var viewerBiome,
                        out _) ||
                    !viewerBiome.Enabled)
                {
                    continue;
                }

                if (_moonlightStreamingQuery.TryComp(viewerGridUid, out var viewerStreaming))
                    IncludeMoonlightStreamingBudget(viewerStreaming);
                PrecollectMoonlightOpeningStreamingBudgets(
                    pSession.AttachedEntity,
                    viewer,
                    attachedXform,
                    viewerXform,
                    worldPos);
            }
        }
    }

    private static int CompareMoonlightChunks(Vector2i a, Vector2i b)
    {
        var result = a.X.CompareTo(b.X);
        return result != 0 ? result : a.Y.CompareTo(b.Y);
    }

    private static bool IsMoonlightChunkRetained(
        HashSet<Vector2i> active,
        MoonlightBiomeStreamingComponent streaming,
        Vector2i chunk)
    {
        return active.Contains(chunk) ||
               streaming.LandingChunks.Contains(chunk) ||
               streaming.AdjacentPrefetchChunks.Contains(chunk);
    }

    private static ulong MoonlightCellMask(int start, int end)
    {
        start = Math.Clamp(start, 0, MoonlightChunkCells);
        end = Math.Clamp(end, start, MoonlightChunkCells);
        var belowEnd = end == MoonlightChunkCells ? ulong.MaxValue : (1UL << end) - 1UL;
        var belowStart = start == 0 ? 0UL : (1UL << start) - 1UL;
        return belowEnd & ~belowStart;
    }

    private int GetMoonlightBackgroundEntitySpawnLimit(
        EntityUid gridUid,
        MoonlightBiomeStreamingComponent streaming)
    {
        var gridLimit = Math.Clamp(
            streaming.BackgroundEntitySpawnsPerTick,
            1,
            MaxMoonlightBackgroundEntitySpawnsPerTick);
        var gridSpawns = _moonlightBackgroundEntitySpawnsByGrid.GetValueOrDefault(gridUid);
        var remaining = Math.Min(
            _moonlightBackgroundEntitySpawnLimit - _moonlightBackgroundEntitySpawns,
            gridLimit - gridSpawns);
        return _moonlightBackgroundEntitySpawns + Math.Max(0, remaining);
    }

    private void RecordMoonlightBackgroundEntitySpawns(EntityUid gridUid, int count)
    {
        if (count <= 0)
            return;

        _moonlightBackgroundEntitySpawns += count;
        _moonlightBackgroundEntitySpawnsByGrid[gridUid] =
            _moonlightBackgroundEntitySpawnsByGrid.GetValueOrDefault(gridUid) + count;
    }

    private bool MoonlightZCacheAlive(MoonlightBiomeStreamingComponent streaming, Vector2i chunk)
    {
        return streaming.CachedZChunks.TryGetValue(chunk, out var deadline) &&
               deadline > _moonlightTiming.CurTime;
    }

    private bool MoonlightBiomeHasForegroundStreamingWork(
        BiomeComponent biome,
        MoonlightBiomeStreamingComponent streaming)
    {
        if (_markerChunks.TryGetValue(biome, out var markerRequests) && markerRequests.Count > 0 ||
            streaming.MarkerAreaScan != null)
            return true;

        foreach (var candidate in _activeChunks[biome])
        {
            if (streaming.AdjacentPrefetchChunks.Contains(candidate))
                continue;
            if (biome.PendingMarkers.ContainsKey(candidate))
                return true;
            if (biome.LoadedChunks.Contains(candidate) || streaming.PartialUnloads.ContainsKey(candidate))
                continue;
            if (streaming.ViewerChunks.Contains(candidate) && !streaming.PartialLoads.ContainsKey(candidate))
                continue;
            return true;
        }

        return false;
    }

    private bool MoonlightStreamingBudgetExpired()
    {
        return Stopwatch.GetElapsedTime(_moonlightStreamingWorkStarted) >= _moonlightStreamingWorkBudget;
    }

    private bool MoonlightStreamingBudgetExpired(MoonlightBiomeStreamingComponent streaming)
    {
        return MoonlightStreamingBudgetExpired();
    }

    private bool TryBeginMoonlightBoundedOperation(bool continuation)
    {
        if (!MoonlightStreamingBudgetExpired())
            return true;
        if (!continuation || _moonlightForcedProgressUsed)
            return false;

        _moonlightForcedProgressUsed = true;
        return true;
    }

    private bool TryBeginMoonlightOpeningOperation(out bool forced)
    {
        forced = false;
        if (!MoonlightStreamingBudgetExpired())
            return true;
        if (_moonlightOpeningForcedProgressUsed)
            return false;

        _moonlightOpeningForcedProgressUsed = true;
        forced = true;
        return true;
    }

    /// <summary>
    /// Processes every procedural Z biome under one server-tick budget. Rotating the first biome
    /// prevents a busy surface (or any fixed entity-query order) from starving deeper levels.
    /// Viewer chunks remain synchronous because Z movement needs their landing tile this tick.
    /// </summary>
    private void ProcessMoonlightStreamingBiomes()
    {
        var count = _moonlightStreamingBiomes.Count;
        if (count == 0)
            return;

        ConfigureMoonlightStreamingLimits();

        var start = _moonlightStreamingStartIndex % count;
        for (var i = 0; i < count; i++)
        {
            var entry = _moonlightStreamingBiomes[(start + i) % count];
            LoadMoonlightViewerChunks(entry.Biome, entry.GridUid, entry.Grid, entry.Biome.Seed, entry.Streaming);
        }

        for (var pass = 0; pass < 2; pass++)
        {
            var unloadPass = _moonlightUnloadFirst ? pass == 0 : pass == 1;
            if (unloadPass)
            {
                for (var i = 0; i < count; i++)
                {
                    var entry = _moonlightStreamingBiomes[(start + i) % count];
                    UnloadMoonlightChunks(entry.Biome, entry.GridUid, entry.Grid, entry.Biome.Seed, entry.Streaming);
                }
                continue;
            }

            _moonlightForegroundStreamingBiomes.Clear();
            foreach (var entry in _moonlightStreamingBiomes)
            {
                if (MoonlightBiomeHasForegroundStreamingWork(entry.Biome, entry.Streaming))
                    _moonlightForegroundStreamingBiomes.Add(entry.GridUid);
            }

            for (var priority = 0; priority < 2; priority++)
            for (var i = 0; i < count; i++)
            {
                var entry = _moonlightStreamingBiomes[(start + i) % count];
                var foreground = _moonlightForegroundStreamingBiomes.Contains(entry.GridUid);
                if (foreground != (priority == 0))
                    continue;

                _markerChunks.TryGetValue(entry.Biome, out var markerRequests);
                PruneMoonlightMarkerAreas(entry.Biome, entry.Streaming, markerRequests);
                BuildMarkerChunks(entry.Biome, entry.GridUid, entry.Grid, entry.Biome.Seed);
                LoadMoonlightPendingMarkerNodes(
                    entry.Biome,
                    entry.GridUid,
                    entry.Grid,
                    entry.Biome.Seed,
                    entry.Streaming);
                LoadMoonlightBackgroundChunks(
                    entry.Biome,
                    entry.GridUid,
                    entry.Grid,
                    entry.Biome.Seed,
                    entry.Streaming,
                    !foreground);
            }
        }

        _moonlightUnloadFirst = !_moonlightUnloadFirst;
        _moonlightStreamingStartIndex = (start + 1) % count;
        _moonlightForegroundStreamingBiomes.Clear();
        _moonlightStreamingBiomes.Clear();
    }

    private void ConfigureMoonlightStreamingLimits()
    {
        var hasBudget = false;
        var budget = TimeSpan.Zero;
        foreach (var entry in _moonlightStreamingBiomes)
        {
            var active = _activeChunks[entry.Biome];
            var runnable = active.Count > 0 ||
                           entry.Streaming.PartialUnloads.Count > 0 ||
                           MoonlightBiomeHasInactivePreviousChunks(entry.Biome, active, entry.Streaming) ||
                           !entry.Streaming.UnloadTrackingInitialized &&
                           (entry.Streaming.PartialLoads.Count > 0 || entry.Biome.LoadedChunks.Count > 0) ||
                           MoonlightBiomeHasReadyUnload(entry.Streaming);
            if (!runnable)
                continue;

            var entryBudget = entry.Streaming.WorkBudget < TimeSpan.Zero
                ? TimeSpan.Zero
                : entry.Streaming.WorkBudget;
            if (!hasBudget || entryBudget < budget)
            {
                budget = entryBudget;
                hasBudget = true;
            }

            if (active.Count > 0 || entry.Streaming.PartialLoads.Count > 0)
            {
                _moonlightBackgroundEntitySpawnLimit = Math.Max(
                    _moonlightBackgroundEntitySpawnLimit,
                    Math.Clamp(
                        entry.Streaming.BackgroundEntitySpawnsPerTick,
                        1,
                        MaxMoonlightBackgroundEntitySpawnsPerTick));
            }

            _moonlightUnloadEntityLimit = Math.Max(
                _moonlightUnloadEntityLimit,
                Math.Clamp(
                    entry.Streaming.UnloadEntitiesPerTick,
                    1,
                    MaxMoonlightUnloadEntitiesPerTick));
        }

        _moonlightStreamingWorkBudget = hasBudget ? budget : TimeSpan.Zero;
        _moonlightStreamingBudgetConfigured = hasBudget;
    }

    private void OnMoonlightTileChanged(ref TileChangedEvent args)
    {
        _moonlightOpeningCache.InvalidateTiles(args.Entity, args.Changes);
        if (_moonlightStreamingQuery.TryComp(args.Entity.Owner, out var streaming) &&
            streaming.OpeningScans.Count > 0)
        {
            if (args.Changes.Length == 0)
            {
                streaming.OpeningScans.Clear();
            }
            else
            {
                var revision = _moonlightOpeningCache.GetRevision(args.Entity);
                _moonlightStaleOpeningScans.Clear();
                foreach (var (key, scan) in streaming.OpeningScans)
                {
                    var invalid = false;
                    foreach (var change in args.Changes)
                    {
                        var tile = change.GridIndices;
                        if (tile.X < scan.FirstTile.X || tile.X > scan.LastTile.X ||
                            tile.Y < scan.FirstTile.Y || tile.Y > scan.LastTile.Y)
                        {
                            continue;
                        }

                        invalid = true;
                        break;
                    }

                    if (invalid)
                        _moonlightStaleOpeningScans.Add(key);
                    else
                        scan.Revision = revision;
                }

                foreach (var key in _moonlightStaleOpeningScans)
                    streaming.OpeningScans.Remove(key);
            }
        }

        if (!_biomeQuery.TryComp(args.Entity.Owner, out var biome))
            return;

        if (_moonlightBiomeTileWrites.Contains(args.Entity.Owner))
            return;

        foreach (var change in args.Changes)
        {
            var chunkOrigin = SharedMapSystem.GetChunkIndices(change.GridIndices, ChunkSize) * ChunkSize;
            biome.ModifiedTiles.GetOrNew(chunkOrigin).Add(change.GridIndices);
        }
    }

    private Box2 AddChunksInRange(
        EntityUid gridUid,
        MapGridComponent grid,
        BiomeComponent biome,
        Vector2 worldPos,
        float pvsScale = 1f,
        EntityUid? physicalViewer = null,
        TransformComponent? physicalViewerXform = null,
        Vector2? physicalWorldPos = null,
        Box2? worldClip = null)
    {
        var loadArea = GetLocalBiomeViewBounds(gridUid, grid, worldPos, pvsScale, worldClip);

        if (_moonlightStreamingQuery.TryComp(gridUid, out var streaming))
        {
            IncludeMoonlightStreamingBudget(streaming);
            var priorityTile = loadArea.Center.Floored();
            var viewerChunk = SharedMapSystem.GetChunkIndices(priorityTile, ChunkSize) * ChunkSize;
            if (!streaming.ViewerCenters.Contains(viewerChunk))
                streaming.ViewerCenters.Add(viewerChunk);
            if (physicalViewer is { } viewerUid && physicalViewerXform != null)
            {
                var tile = _mapSystem.WorldToTile(gridUid, grid, physicalWorldPos ?? worldPos);
                var physicalChunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
                streaming.ViewerChunks.Add(physicalChunk);
                AddMoonlightViewerSafetyCells(
                    viewerUid,
                    physicalViewerXform,
                    gridUid,
                    grid,
                    streaming,
                    tile);
            }
        }

        var enumerator = new ChunkIndicesEnumerator(loadArea, ChunkSize);

        while (enumerator.MoveNext(out var chunkOrigin))
        {
            var chunk = chunkOrigin.Value * ChunkSize;
            streaming?.AdjacentPrefetchChunks.Remove(chunk);
            _activeChunks[biome].Add(chunk);
        }

        return loadArea;
    }

    /// <summary>
    /// Matches PVS' grid handling: transform only the eye center into grid-local coordinates and
    /// build an axis-aligned square there. Transforming a world AABB would over-expand rotated
    /// grids and synchronously request chunks PVS itself cannot see.
    /// </summary>
    private Box2 GetLocalBiomeViewBounds(
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2 worldPos,
        float pvsScale,
        Box2? worldClip = null)
    {
        var tileSize = MathF.Max(grid.TileSize, float.Epsilon);
        var inverse = _transform.GetInvWorldMatrix(gridUid);
        var localCenter = Vector2.Transform(worldPos, inverse) / tileSize;
        var range = _moonlightLoadRange * MathF.Max(pvsScale, 0.1f) / tileSize;
        var bounds = new Box2(-range, -range, range, range).Translated(localCenter);
        if (worldClip is not { } clip)
            return bounds;

        var localClipMetres = inverse.TransformBox(clip);
        var localClip = new Box2(
            localClipMetres.BottomLeft / tileSize,
            localClipMetres.TopRight / tileSize);
        return bounds.Intersect(localClip);
    }
}
