using System.Threading;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.GameTicking;
using Content.Shared.Maps;
using Robust.Shared.CPUJob.JobQueues;
using Robust.Shared.CPUJob.JobQueues.Queues;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Moonlight.ZCollapse;

/// <summary>
/// Recalculates support across a Z-network before processing collapse timers on its grids.
/// </summary>
public sealed partial class MoonlightZCollapseSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private MoonlightSharedZLevelsSystem _zLevel = default!;
    [Dependency] private ITileDefinitionManager _tileDefMan = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IComponentFactory _compFactory = default!;

    [Dependency] private EntityQuery<MoonlightGridStabilityComponent> _stabilityQuery = default!;
    [Dependency] private EntityQuery<MapGridComponent> _gridQuery = default!;
    [Dependency] private EntityQuery<MoonlightZMapComponent> _zMapQuery = default!;
    [Dependency] private EntityQuery<MoonlightZMapNetworkComponent> _zNetworkQuery = default!;
    [Dependency] private EntityQuery<TransformComponent> _xformQuery = default!;
    [Dependency] private EntityQuery<MapComponent> _mapCompQuery = default!;
    [Dependency] private EntityQuery<TileHistoryComponent> _tileHistoryQuery = default!;

    private const double JobTimeSlice = 0.005;
    private const int MaxDiscardedJobs = 3;

    private readonly JobQueue _jobQueue = new(JobTimeSlice);
    private readonly Dictionary<EntityUid, PendingJob> _inFlightJobs = new();
    private readonly HashSet<EntityUid> _dirtyColumns = new();
    private readonly Dictionary<EntityUid, int> _discardedJobs = new();

    public override void Initialize()
    {
        base.Initialize();

        InitializeEvents();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        foreach (var pending in _inFlightJobs.Values)
        {
            pending.Cancellation.Cancel();
            pending.Cancellation.Dispose();
        }

        _inFlightJobs.Clear();
        _dirtyColumns.Clear();
        _discardedJobs.Clear();
        _gridsWithTimers.Clear();
        _dueTiles.Clear();
        _debugDirtyGrids.Clear();
        _pendingIndexScan.Clear();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        ProcessPendingIndexScans();
        StartPendingJobs();
        _jobQueue.Process();
        CollectFinishedJobs();
        ProcessPendingCollapses();
        PushDirtySnapshots();
    }

    internal void StartPendingJobs()
    {
        foreach (var columnId in _dirtyColumns)
        {
            if (_inFlightJobs.ContainsKey(columnId))
                continue;

            _dirtyColumns.Remove(columnId);
            var column = GetColumn(columnId, _stabilityQuery.HasComponent);
            if (column.Count == 0)
            {
                _discardedJobs.Remove(columnId);
                continue;
            }

            var cts = new CancellationTokenSource();
            var job = CreateStabilityJob(column, JobTimeSlice, cts.Token);
            _inFlightJobs.Add(columnId, new PendingJob(job, cts, column));
            _jobQueue.EnqueueJob(job);
        }
    }

    private void CollectFinishedJobs()
    {
        var ranSynchronousJob = false;
        foreach (var (columnId, (job, cts, grids)) in _inFlightJobs)
        {
            if (job.Status != JobStatus.Finished)
                continue;

            _inFlightJobs.Remove(columnId);
            cts.Dispose();
            if (!_dirtyColumns.Contains(columnId))
            {
                _discardedJobs.Remove(columnId);
                ApplyJobResult(grids, job);
                continue;
            }

            // Continuous edits can starve collapse timers. Recompute at most one column synchronously per tick.
            var discarded = _discardedJobs.GetValueOrDefault(columnId) + 1;
            if (discarded < MaxDiscardedJobs || ranSynchronousJob)
            {
                _discardedJobs[columnId] = discarded;
                continue;
            }

            _discardedJobs.Remove(columnId);
            _dirtyColumns.Remove(columnId);
            var current = GetColumn(columnId, _stabilityQuery.HasComponent);
            if (current.Count == 0)
                continue;

            // A zero time limit disables suspension in Job.SuspendIfOutOfTime.
            var fresh = CreateStabilityJob(current, 0, CancellationToken.None);
            fresh.Run();
            ApplyJobResult(current, fresh);
            ranSynchronousJob = true;
        }
    }

    private void ApplyJobResult(List<EntityUid> grids, StabilityJob job)
    {
        if (job.Exception != null)
        {
            Log.Error($"ZCollapse: stability job faulted: {job.Exception}");
            return;
        }

        foreach (var gridUid in grids)
        {
            if (_stabilityQuery.TryComp(gridUid, out var comp))
                comp.Stability.Clear();
        }

        if (job.Result is { } result)
        {
            foreach (var ((gridUid, tile), value) in result)
            {
                if (_stabilityQuery.TryComp(gridUid, out var comp))
                    comp.Stability[tile] = value;
            }
        }

        foreach (var gridUid in grids)
        {
            if (!_stabilityQuery.TryComp(gridUid, out var comp) || !_gridQuery.TryComp(gridUid, out var grid))
                continue;

            ScheduleCollapsingTiles((gridUid, grid), comp);
            _debugDirtyGrids.Add(gridUid);
        }
    }

    // Supports connect floors, so one change invalidates the entire column.
    private void MarkDirty(EntityUid gridUid) => _dirtyColumns.Add(GetColumnId(gridUid));

    private EntityUid GetColumnId(EntityUid gridUid)
    {
        if (TryGetOwningMap(gridUid, out var mapUid) &&
            _zMapQuery.TryComp(mapUid, out var zMap) &&
            zMap.NetworkUid.IsValid())
        {
            return zMap.NetworkUid;
        }

        return gridUid;
    }

    private List<EntityUid> GetColumn(EntityUid columnId, Func<EntityUid, bool> participates)
    {
        if (!_zNetworkQuery.TryComp(columnId, out var network))
            return participates(columnId) && !TerminatingOrDeleted(columnId) ? [columnId] : [];

        var grids = new List<EntityUid>();
        foreach (var level in network.SortedZLevels)
        {
            if (!_mapCompQuery.TryComp(level, out var map))
                continue;

            foreach (var grid in _map.GetAllGrids(map.MapId))
            {
                if (participates(grid.Owner) && !TerminatingOrDeleted(grid.Owner))
                    grids.Add(grid.Owner);
            }
        }

        return grids;
    }

    private bool TryGetOwningMap(EntityUid gridUid, out EntityUid mapUid)
    {
        mapUid = EntityUid.Invalid;
        if (!_xformQuery.TryGetComponent(gridUid, out var xform))
            return false;

        mapUid = xform.MapUid ?? EntityUid.Invalid;
        return mapUid.IsValid();
    }

    private bool IsFoundationGrid(EntityUid gridUid)
    {
        return TryGetOwningMap(gridUid, out var mapUid) &&
               _zMapQuery.TryGetComponent(mapUid, out var zMap) &&
               zMap.Depth == 0;
    }

    private bool IsNaturalTerrain(Tile tile)
    {
        return !tile.IsEmpty && _tileDefMan[tile.TypeId] is ContentTileDefinition { NaturalTerrain: true };
    }

    private bool IsConstructedTile(Tile tile) => !tile.IsEmpty && !IsNaturalTerrain(tile);

    private bool IsPermanentTile(Tile tile)
    {
        return _tileDefMan[tile.TypeId] is ContentTileDefinition { Indestructible: true } or
            ContentTileDefinition { NaturalTerrain: true };
    }

    private static List<ProtoId<ContentTileDefinition>>? GetTileLayers(TileHistoryComponent? history, Vector2i tile)
    {
        if (history == null)
            return null;

        var indices = SharedMapSystem.GetChunkIndices(tile, TileSystem.ChunkSize);
        if (!history.ChunkHistory.TryGetValue(indices, out var chunk) ||
            !chunk.History.TryGetValue(tile, out var stack) ||
            stack.Count == 0)
        {
            return null;
        }

        return stack;
    }

    private bool HasNaturalUnderlay(TileHistoryComponent? history, Vector2i tile)
    {
        return GetTileLayers(history, tile) is { } stack &&
               !string.IsNullOrEmpty(stack[0].Id) &&
               _tileDefMan.TryGetDefinition(stack[0], out var original) &&
               original is ContentTileDefinition { NaturalTerrain: true };
    }

    private readonly record struct PendingJob(
        StabilityJob Job,
        CancellationTokenSource Cancellation,
        List<EntityUid> Grids);
}
