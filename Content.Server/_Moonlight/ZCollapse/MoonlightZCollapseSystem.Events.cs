namespace Content.Server._Moonlight.ZCollapse;

// Keep the construction and anchor indices in sync and mark affected grids dirty. No computation
// happens here — see MoonlightZCollapseSystem.cs for the actual recompute pipeline.
public sealed partial class MoonlightZCollapseSystem
{
    private void InitializeEvents()
    {
        SubscribeLocalEvent<MoonlightGridStabilityCoreComponent, AnchorStateChangedEvent>(OnCoreAnchorChanged);

        SubscribeLocalEvent<MoonlightGridStabilitySupportComponent, AnchorStateChangedEvent>(OnSupportAnchorChanged);

        SubscribeLocalEvent<MoonlightGridStabilityComponent, ComponentInit>(OnStabilityComponentInit);
        SubscribeLocalEvent<MoonlightGridStabilityComponent, TileChangedEvent>(OnTileChanged);
        SubscribeLocalEvent<MoonlightGridStabilityComponent, MapInitEvent>(OnStabilityMapInit);
        SubscribeLocalEvent<MoonlightGridStabilityComponent, GridSplitEvent>(OnGridSplit);
    }

    // Entities anchored from map/prototype data never raise AnchorStateChangedEvent (they start
    // already-anchored) — that's what the deferred MapInit index scan is for, not this handler.
    // Deleting an anchored entity does go through here: entity termination detaches it first, which
    // raises AnchorStateChangedEvent(Anchored: false) before the entity is actually gone.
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

    private void OnSupportAnchorChanged(Entity<MoonlightGridStabilitySupportComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (args.Transform.GridUid is not { } gridUid || !_stabilityQuery.TryGetComponent(gridUid, out var comp))
            return;

        if (args.Anchored)
            comp.Supports.Add(ent.Owner);
        else
            comp.Supports.Remove(ent.Owner);

        // Marking just this grid is enough — GetColumn() pulls in every Z-adjacent participating grid
        // (including whichever one this Support bridges to) the moment a job actually starts for it.
        MarkDirty(gridUid);
    }

    // Externally-caused tile add/remove (RCD, explosions, etc). No special-cased math for "inherit
    // from neighbor" or "reap immediately if unsupported" — the next full recompute derives both
    // correctly from ground truth on its own.
    private void OnTileChanged(Entity<MoonlightGridStabilityComponent> ent, ref TileChangedEvent args)
    {
        var changedConstruction = false;
        foreach (var change in args.Changes)
        {
            var wasConstructed = IsConstructedTile(change.OldTile);
            var isConstructed = IsConstructedTile(change.NewTile);
            if (!wasConstructed && !isConstructed)
            {
                continue;
            }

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
        if (_gridQuery.HasComponent(ent.Owner))
            _pendingIndexScan.Add(ent.Owner);
    }

    // Reparented entities during a grid split may not raise ReAnchorEvent either — deferring both the
    // old and new grid(s) into the same index-scan pass as MapInit self-corrects regardless of what
    // events did or didn't fire during the split.
    private void OnGridSplit(Entity<MoonlightGridStabilityComponent> ent, ref GridSplitEvent args)
    {
        _pendingIndexScan.Add(ent.Owner);

        foreach (var newGrid in args.NewGrids)
        {
            EnsureComp<MoonlightGridStabilityComponent>(newGrid);
            _pendingIndexScan.Add(newGrid);
        }
    }
}


