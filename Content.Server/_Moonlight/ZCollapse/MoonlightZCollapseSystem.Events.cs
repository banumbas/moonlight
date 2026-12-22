namespace Content.Server._Moonlight.ZCollapse;

public sealed partial class MoonlightZCollapseSystem
{
    // Child entities may still be initializing or changing parents during a grid split.
    private readonly HashSet<EntityUid> _pendingIndexScan = new();

    private void InitializeEvents()
    {
        SubscribeLocalEvent<MoonlightGridStabilityCoreComponent, AnchorStateChangedEvent>(OnCoreAnchorChanged);
        SubscribeLocalEvent<MoonlightGridStabilitySupportComponent, AnchorStateChangedEvent>(OnSupportAnchorChanged);

        SubscribeLocalEvent<MoonlightGridStabilityComponent, ComponentInit>(OnStabilityComponentInit);
        SubscribeLocalEvent<MoonlightGridStabilityComponent, TileChangedEvent>(OnTileChanged);
        SubscribeLocalEvent<MoonlightGridStabilityComponent, MapInitEvent>(OnStabilityMapInit);
        SubscribeLocalEvent<MoonlightGridStabilityComponent, PostGridSplitEvent>(OnGridSplit);
    }

    private void OnCoreAnchorChanged(Entity<MoonlightGridStabilityCoreComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is not { } gridUid || !_stabilityQuery.TryGetComponent(gridUid, out var comp))
            return;

        if (args.Anchored)
            comp.Cores.Add(ent.Owner);
        else
            comp.Cores.Remove(ent.Owner);

        MarkDirty(gridUid);
    }

    private void OnSupportAnchorChanged(
        Entity<MoonlightGridStabilitySupportComponent> ent,
        ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is not { } gridUid || !_stabilityQuery.TryGetComponent(gridUid, out var comp))
            return;

        if (args.Anchored)
            comp.Supports.Add(ent.Owner);
        else
            comp.Supports.Remove(ent.Owner);

        MarkDirty(gridUid);
    }

    private void OnTileChanged(Entity<MoonlightGridStabilityComponent> ent, ref TileChangedEvent args)
    {
        var changedConstruction = false;
        foreach (var change in args.Changes)
        {
            if (change.OldTile.TypeId == change.NewTile.TypeId)
                continue;

            var wasConstructed = IsConstructedTile(change.OldTile);
            var isConstructed = IsConstructedTile(change.NewTile);
            if (!wasConstructed && !isConstructed)
                continue;

            ent.Comp.UnsupportedMapTiles.Remove(change.GridIndices);
            if (isConstructed)
                ent.Comp.ConstructedTiles.Add(change.GridIndices);
            else
            {
                ent.Comp.ConstructedTiles.Remove(change.GridIndices);
                ent.Comp.PendingCollapses.Remove(change.GridIndices);
            }

            changedConstruction = true;
        }

        // Foundation terrain cannot collapse. Its support and core events dirty the column.
        if (changedConstruction && !IsFoundationGrid(ent.Owner))
            MarkDirty(ent.Owner);
    }

    private void OnStabilityMapInit(Entity<MoonlightGridStabilityComponent> ent, ref MapInitEvent args)
    {
        if (_gridQuery.HasComponent(ent.Owner))
            _pendingIndexScan.Add(ent.Owner);
    }

    private void OnStabilityComponentInit(Entity<MoonlightGridStabilityComponent> ent, ref ComponentInit args)
    {
        if (!_gridQuery.TryComp(ent.Owner, out var grid))
            return;

        foreach (var tile in _map.GetAllTiles(ent.Owner, grid))
        {
            if (!IsConstructedTile(tile.Tile))
                continue;

            ent.Comp.ConstructedTiles.Add(tile.GridIndices);
            ent.Comp.UnsupportedMapTiles.Add(tile.GridIndices);
        }

        _pendingIndexScan.Add(ent.Owner);
    }

    private void OnGridSplit(Entity<MoonlightGridStabilityComponent> ent, ref PostGridSplitEvent args)
    {
        var newGrid = args.Grid;
        var fragment = EnsureComp<MoonlightGridStabilityComponent>(newGrid);

        CopySplitTileState(ent, (newGrid, fragment));

        _pendingIndexScan.Add(ent.Owner);
        _pendingIndexScan.Add(newGrid);
        MarkDirty(ent.Owner);
        MarkDirty(newGrid);
    }

    private void CopySplitTileState(
        Entity<MoonlightGridStabilityComponent> source,
        Entity<MoonlightGridStabilityComponent> fragment)
    {
        fragment.Comp.UnsupportedMapTiles.Clear();
        if (source.Comp.UnsupportedMapTiles.Count == 0 && source.Comp.PendingCollapses.Count == 0)
            return;

        if (!_gridQuery.TryComp(source, out var sourceGrid) || !_gridQuery.TryComp(fragment, out var fragmentGrid))
            return;

        // A fragment has a new origin. Match cells in world space before the source grid clears them.
        foreach (var tile in fragment.Comp.ConstructedTiles)
        {
            var world = _map.GridTileToWorld(fragment, fragmentGrid, tile);
            var oldTile = _map.TileIndicesFor(source, sourceGrid, world);
            if (source.Comp.UnsupportedMapTiles.Contains(oldTile))
                fragment.Comp.UnsupportedMapTiles.Add(tile);

            if (source.Comp.PendingCollapses.TryGetValue(oldTile, out var deadline))
                fragment.Comp.PendingCollapses[tile] = deadline;
        }
    }

    private void ProcessPendingIndexScans()
    {
        if (_pendingIndexScan.Count == 0)
            return;

        foreach (var gridUid in _pendingIndexScan)
        {
            if (!_stabilityQuery.TryComp(gridUid, out var comp))
                continue;

            comp.Cores.Clear();
            comp.Supports.Clear();
            MarkDirty(gridUid);
        }

        // Scan anchored entities once for the entire batch, even when an impact creates many fragments.
        var cores = AllEntityQuery<MoonlightGridStabilityCoreComponent, TransformComponent>();
        while (cores.MoveNext(out var uid, out _, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } grid || !_pendingIndexScan.Contains(grid))
                continue;

            if (_stabilityQuery.TryComp(grid, out var comp))
                comp.Cores.Add(uid);
        }

        var supports = AllEntityQuery<MoonlightGridStabilitySupportComponent, TransformComponent>();
        while (supports.MoveNext(out var uid, out _, out var xform))
        {
            if (!xform.Anchored || xform.GridUid is not { } grid || !_pendingIndexScan.Contains(grid))
                continue;

            if (_stabilityQuery.TryComp(grid, out var comp))
                comp.Supports.Add(uid);
        }

        _pendingIndexScan.Clear();
    }
}
