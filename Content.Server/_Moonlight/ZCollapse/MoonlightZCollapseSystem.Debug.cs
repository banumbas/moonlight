using System.Linq;
using Content.Shared._Moonlight.ZCollapse.Events;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using StabilityNode = (Robust.Shared.GameObjects.EntityUid Grid, Robust.Shared.Maths.Vector2i Tile);

namespace Content.Server._Moonlight.ZCollapse;

public sealed partial class MoonlightZCollapseSystem
{
    // Maps in the editor have no stability component to signal changes.
    private static readonly TimeSpan PreviewRefreshInterval = TimeSpan.FromSeconds(0.5);

    private readonly HashSet<ICommonSession> _debugSessions = new();
    private readonly HashSet<EntityUid> _debugDirtyGrids = new();
    private TimeSpan _nextPreviewRefresh;

    /// <summary>Toggles <c>showgridstability</c> and sends the initial snapshot when enabled.</summary>
    public void ToggleDebugView(ICommonSession session)
    {
        var isEnabled = _debugSessions.Add(session);
        if (!isEnabled)
            _debugSessions.Remove(session);

        RaiseNetworkEvent(new MoonlightZCollapseOverlayToggledEvent(isEnabled), session.Channel);
        if (isEnabled)
            SendFullSnapshot(session);
    }

    private void SendFullSnapshot(ICommonSession session)
    {
        var snapshot = new Dictionary<NetEntity, Dictionary<Vector2i, int>>();
        var query = AllEntityQuery<MoonlightGridStabilityComponent>();
        while (query.MoveNext(out var gridUid, out var comp))
        {
            if (_gridQuery.TryGetComponent(gridUid, out var grid))
                snapshot[GetNetEntity(gridUid)] = BuildOverlayTiles(gridUid, grid, comp.Stability);
        }

        AddPreviewSnapshots(snapshot);
        RaiseNetworkEvent(new MoonlightZCollapseOverlaySnapshotEvent(snapshot), session);
    }

    private void PushDirtySnapshots()
    {
        if (_debugSessions.Count == 0)
        {
            _debugDirtyGrids.Clear();
            return;
        }

        var snapshot = new Dictionary<NetEntity, Dictionary<Vector2i, int>>();
        foreach (var gridUid in _debugDirtyGrids)
        {
            if (_stabilityQuery.TryComp(gridUid, out var comp) && _gridQuery.TryComp(gridUid, out var grid))
                snapshot[GetNetEntity(gridUid)] = BuildOverlayTiles(gridUid, grid, comp.Stability);
        }

        _debugDirtyGrids.Clear();

        if (_timing.CurTime >= _nextPreviewRefresh)
        {
            _nextPreviewRefresh = _timing.CurTime + PreviewRefreshInterval;
            AddPreviewSnapshots(snapshot);
        }

        if (snapshot.Count == 0)
            return;

        var ev = new MoonlightZCollapseOverlaySnapshotEvent(snapshot);
        foreach (var session in _debugSessions.ToArray())
        {
            if (session.Status != SessionStatus.InGame)
                _debugSessions.Remove(session);
            else
                RaiseNetworkEvent(ev, session);
        }
    }

    private bool IsZCollapseEligible(EntityUid gridUid)
    {
        if (_stabilityQuery.HasComponent(gridUid))
            return true;

        if (!TryGetOwningMap(gridUid, out var mapUid) ||
            !_zMapQuery.TryGetComponent(mapUid, out var zMap) ||
            !_zNetworkQuery.TryGetComponent(zMap.NetworkUid, out var network))
            return false;

        return network.Components.TryGetComponent<MoonlightGridStabilityComponent>(_compFactory, out _);
    }

    private void AddPreviewSnapshots(Dictionary<NetEntity, Dictionary<Vector2i, int>> snapshot)
    {
        var visited = new HashSet<EntityUid>();
        var query = AllEntityQuery<MoonlightZMapComponent, MapComponent>();
        while (query.MoveNext(out _, out _, out var mapComp))
        {
            foreach (var grid in _map.GetAllGrids(mapComp.MapId))
            {
                var gridUid = grid.Owner;
                if (_stabilityQuery.HasComponent(gridUid) || visited.Contains(gridUid) || !IsZCollapseEligible(gridUid))
                    continue;

                var column = GetColumn(GetColumnId(gridUid), IsZCollapseEligible);
                var stabilityByGrid = ComputePreviewColumn(column);
                foreach (var member in column)
                {
                    visited.Add(member);
                    if (!_gridQuery.TryComp(member, out var gridComp))
                        continue;

                    var stability = stabilityByGrid.GetValueOrDefault(member) ?? new Dictionary<Vector2i, int>();
                    snapshot[GetNetEntity(member)] = BuildOverlayTiles(member, gridComp, stability);
                }
            }
        }
    }

    // Before map initialization, scan the grid directly without attaching stability components.
    private Dictionary<EntityUid, Dictionary<Vector2i, int>> ComputePreviewColumn(List<EntityUid> column)
    {
        var gridsByMap = IndexGridsByMap(column);
        var graph = new SupportGraph();
        var gridsByUid = new Dictionary<EntityUid, MapGridComponent>();

        foreach (var gridUid in column)
        {
            if (!_gridQuery.TryComp(gridUid, out var grid))
                continue;

            gridsByUid[gridUid] = grid;
            if (IsFoundationGrid(gridUid))
                continue;

            _tileHistoryQuery.TryComp(gridUid, out var history);
            foreach (var tileRef in _map.GetAllTiles(gridUid, grid))
            {
                if (IsConstructedTile(tileRef.Tile))
                    AddConstruction(graph, (gridUid, tileRef.GridIndices), history);
            }
        }

        var cores = AllEntityQuery<MoonlightGridStabilityCoreComponent, TransformComponent>();
        while (cores.MoveNext(out _, out var core, out var xform))
        {
            if (xform.GridUid is not { } gridUid || !xform.Anchored || !gridsByUid.TryGetValue(gridUid, out var grid))
                continue;

            var tile = _map.TileIndicesFor(gridUid, grid, xform.Coordinates);
            graph.AddSource((gridUid, tile), core.LevitationForce);
        }

        var supports = AllEntityQuery<MoonlightGridStabilitySupportComponent, TransformComponent>();
        while (supports.MoveNext(out _, out var support, out var xform))
        {
            if (xform.GridUid is not { } gridUid || !xform.Anchored || !gridsByUid.TryGetValue(gridUid, out var grid))
                continue;

            _tileHistoryQuery.TryComp(gridUid, out var history);
            var foundation = IsFoundationGrid(gridUid);
            var upperGrids = GetUpperGrids(gridUid, gridsByMap);
            AddSupport(graph, (gridUid, grid), xform, support, foundation, history, upperGrids);
        }

        var stability = new Dictionary<StabilityNode, int>();
        var queue = new Queue<(StabilityNode Node, int Value)>();
        MoonlightStabilityFloodFill.SeedCores(stability, queue, graph.Nodes, graph.Sources);
        MoonlightStabilityFloodFill.Process(queue, stability, graph.Nodes, graph.Bridges);

        var byGrid = new Dictionary<EntityUid, Dictionary<Vector2i, int>>();
        foreach (var ((gridUid, tile), value) in stability)
        {
            if (!byGrid.TryGetValue(gridUid, out var tiles))
                byGrid[gridUid] = tiles = new();

            tiles[tile] = value;
        }

        return byGrid;
    }

    internal Dictionary<Vector2i, int> BuildOverlayTiles(
        EntityUid gridUid,
        MapGridComponent grid,
        Dictionary<Vector2i, int> stability)
    {
        var result = new Dictionary<Vector2i, int>(stability);
        var foundation = IsFoundationGrid(gridUid);
        var protectedTiles = _stabilityQuery.CompOrNull(gridUid)?.UnsupportedMapTiles;

        foreach (var tileRef in _map.GetAllTiles(gridUid, grid))
        {
            var tile = tileRef.GridIndices;
            if (foundation || IsPermanentTile(tileRef.Tile))
            {
                result[tile] = 20;
                continue;
            }

            if (result.ContainsKey(tile))
                continue;

            // In the editor, unsupported tiles will be protected when the map initializes.
            result[tile] = protectedTiles == null || protectedTiles.Contains(tile)
                ? MoonlightZCollapseOverlaySnapshotEvent.ProtectedMapTile
                : 0;
        }

        return result;
    }
}
