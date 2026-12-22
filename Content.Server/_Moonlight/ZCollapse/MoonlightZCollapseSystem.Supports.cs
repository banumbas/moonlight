using System.Threading;
using Content.Shared.Maps;
using Robust.Shared.Map.Components;
using StabilityNode = (Robust.Shared.GameObjects.EntityUid Grid, Robust.Shared.Maths.Vector2i Tile);

namespace Content.Server._Moonlight.ZCollapse;

public sealed partial class MoonlightZCollapseSystem
{
    // Gameplay and the mapping overlay build the same support graph from different sources.
    [Dependency] private EntityQuery<MoonlightGridStabilityCoreComponent> _coreQuery = default!;
    [Dependency] private EntityQuery<MoonlightGridStabilitySupportComponent> _supportQuery = default!;

    private StabilityJob CreateStabilityJob(List<EntityUid> column, double timeSlice, CancellationToken token)
    {
        var gridsByMap = IndexGridsByMap(column);
        var graph = new SupportGraph();
        foreach (var gridUid in column)
        {
            if (!_stabilityQuery.TryComp(gridUid, out var comp) || !_gridQuery.TryComp(gridUid, out var grid))
                continue;

            var foundation = IsFoundationGrid(gridUid);
            _tileHistoryQuery.TryComp(gridUid, out var history);
            if (!foundation)
            {
                foreach (var tile in comp.ConstructedTiles)
                {
                    AddConstruction(graph, (gridUid, tile), history);
                }
            }

            foreach (var coreUid in comp.Cores)
            {
                if (!_coreQuery.TryComp(coreUid, out var core) || !_xformQuery.TryComp(coreUid, out var xform))
                    continue;

                var tile = _map.TileIndicesFor(gridUid, grid, xform.Coordinates);
                graph.AddSource((gridUid, tile), core.LevitationForce);
            }

            var upperGrids = GetUpperGrids(gridUid, gridsByMap);
            foreach (var supportUid in comp.Supports)
            {
                if (!_supportQuery.TryComp(supportUid, out var support) ||
                    !_xformQuery.TryComp(supportUid, out var xform))
                {
                    continue;
                }

                AddSupport(graph, (gridUid, grid), xform, support, foundation, history, upperGrids);
            }
        }

        return new StabilityJob(timeSlice, graph.Nodes, graph.Sources, graph.Bridges, token);
    }

    private void AddConstruction(in SupportGraph graph, StabilityNode node, TileHistoryComponent? history)
    {
        graph.Nodes.Add(node);
        if (HasNaturalUnderlay(history, node.Tile))
            graph.Sources.Add((node.Grid, node.Tile, 1));
    }

    private void AddSupport(
        in SupportGraph graph,
        Entity<MapGridComponent> grid,
        TransformComponent xform,
        MoonlightGridStabilitySupportComponent support,
        bool foundation,
        TileHistoryComponent? history,
        List<SupportGrid>? upperGrids)
    {
        var tile = _map.TileIndicesFor(grid.Owner, grid.Comp, xform.Coordinates);
        if (foundation || IsNaturalFoundation(grid.Comp, tile, history))
        {
            var strength = Math.Max(1, support.SupportStrength + support.TransferLoss);
            graph.AddSource((grid.Owner, tile), strength);
        }

        if (upperGrids == null)
            return;

        var world = _transform.GetWorldPosition(xform);
        foreach (var (upper, bounds) in upperGrids)
        {
            if (bounds is { } area && !area.Contains(world))
                continue;

            var upperTile = _map.WorldToTile(upper.Owner, upper.Comp, world);
            if (!_map.TryGetTile(upper.Comp, upperTile, out var coveredTile) || coveredTile.IsEmpty)
                continue;

            graph.Connect((grid.Owner, tile), (upper.Owner, upperTile), support.SupportStrength, support.TransferLoss);
        }
    }

    private bool IsNaturalFoundation(MapGridComponent grid, Vector2i tile, TileHistoryComponent? history)
    {
        return _map.TryGetTile(grid, tile, out var current) && !current.IsEmpty &&
               (IsNaturalTerrain(current) || HasNaturalUnderlay(history, tile));
    }

    private Dictionary<EntityUid, List<SupportGrid>> IndexGridsByMap(List<EntityUid> grids)
    {
        var byMap = new Dictionary<EntityUid, List<SupportGrid>>();
        foreach (var uid in grids)
        {
            if (!TryGetOwningMap(uid, out var mapUid) || !_gridQuery.TryComp(uid, out var grid))
                continue;

            if (!byMap.TryGetValue(mapUid, out var onMap))
                byMap[mapUid] = onMap = new List<SupportGrid>();

            // Only regular unit-tile grids have reliable bounds for rejecting distant fragments.
            Box2? bounds = uid == mapUid || grid.TileSize != 1
                ? null
                : _transform.GetWorldMatrix(uid).TransformBox(grid.LocalAABB);
            onMap.Add(new SupportGrid((uid, grid), bounds));
        }

        return byMap;
    }

    private List<SupportGrid>? GetUpperGrids(
        EntityUid gridUid,
        Dictionary<EntityUid, List<SupportGrid>> gridsByMap)
    {
        if (!TryGetOwningMap(gridUid, out var mapUid) ||
            !_zMapQuery.TryComp(mapUid, out var zMap) ||
            !_zLevel.TryMapUp((mapUid, zMap), out var aboveMap))
        {
            return null;
        }

        return gridsByMap.GetValueOrDefault(aboveMap.Owner);
    }

    private readonly record struct SupportGrid(Entity<MapGridComponent> Grid, Box2? WorldBounds);

    private readonly struct SupportGraph()
    {
        public readonly HashSet<StabilityNode> Nodes = new();
        public readonly List<(EntityUid Grid, Vector2i Tile, int Value)> Sources = new();
        public readonly Dictionary<StabilityNode, List<(StabilityNode Node, int Strength, int Loss)>> Bridges = new();

        public void AddSource(StabilityNode node, int value)
        {
            Nodes.Add(node);
            Sources.Add((node.Grid, node.Tile, value));
        }

        public void Connect(StabilityNode lower, StabilityNode upper, int strength, int loss)
        {
            AddBridge(lower, upper, strength, loss);
            AddBridge(upper, lower, strength, loss);
        }

        private void AddBridge(StabilityNode from, StabilityNode to, int strength, int loss)
        {
            if (!Bridges.TryGetValue(from, out var links))
                Bridges[from] = links = new();

            links.Add((to, strength, loss));
        }
    }
}
