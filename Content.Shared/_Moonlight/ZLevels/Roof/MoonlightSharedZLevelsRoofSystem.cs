/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Linq;
using System.Numerics;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared._Moonlight.ZLevels.Roof;

/// <summary>
/// Systems that automatically covers tiles with roofs (or removes roofs)
/// if there is a tile on one of the levels above in the ZLevels Map or Grid network.
/// </summary>
public abstract partial class MoonlightSharedZLevelsRoofSystem : EntitySystem
{
    [Dependency] protected MoonlightSharedZLevelsSystem ZLevel = null!;
    [Dependency] protected SharedRoofSystem Roof = null!;
    [Dependency] protected SharedMapSystem Map = null!;
    [Dependency] protected SharedTransformSystem Xform = null!;
    [Dependency] protected ITileDefinitionManager TilDefMan = null!;

    [Dependency] protected EntityQuery<MapGridComponent> GridQuery = default!;
    [Dependency] protected EntityQuery<RoofComponent> RoofQuery = default!;
    [Dependency] protected EntityQuery<MoonlightZMapComponent> ZMapQuery = default!;
    [Dependency] protected EntityQuery<TransformComponent> XformQuery = default!;
    [Dependency] private EntityQuery<MoonlightZLevelRoofComponent> _zRoofQuery = default!;
    [Dependency] private EntityQuery<MoonlightPlanetaryGridRoofComponent> _planetaryRoofQuery = default!;

    private readonly HashSet<Vector2i> _changedWorldTiles = new();
    private readonly HashSet<Vector2i> _coveredWorldTiles = new();
    private readonly HashSet<Vector2i> _opaqueOnLevel = new();
    private readonly List<(Vector2i Index, bool Value)> _roofBatch = new();

    /// <summary>
    /// Roof state is server-authoritative and networked. Keeping tile propagation off the client
    /// avoids repeating procedural chunk work when replicated tile batches arrive.
    /// </summary>
    protected void InitializeTilePropagation()
    {
        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged);
    }

    protected bool HasMapRoofGrid(EntityUid gridUid) =>
        _zRoofQuery.HasComp(gridUid) || _planetaryRoofQuery.HasComp(gridUid);

    private void OnTileChanged(ref TileChangedEvent args)
    {
        var ent = args.Entity;
        if (args.Changes.Length == 0 || !HasMapRoofGrid(ent.Owner))
            return;

        EntityUid? mapUid = null;
        if (ZMapQuery.HasComp(ent))
            mapUid = ent.Owner;
        else if (XformQuery.TryGetComponent(ent, out var xform))
            mapUid = xform.MapUid;

        if (mapUid is { } map && ZMapQuery.HasComp(map))
            OnMapTileChanged(map, ent, args);
        else if (RoofQuery.TryComp(ent, out var currentRoof))
            OnGridTileChanged(ent, ent.Comp, currentRoof, args);
    }

    /// <summary>
    /// Planetary map path: propagate roof state down through the z-map network.
    /// </summary>
    private void OnMapTileChanged(
        EntityUid mapUid,
        Entity<MapGridComponent> grid,
        TileChangedEvent args)
    {
        if (!ZLevel.TryGetMapNetwork(mapUid, out var network))
            return;

        _changedWorldTiles.Clear();
        Matrix3x2? gridToWorld = null;
        foreach (var change in args.Changes)
        {
            if (change.OldTile.TypeId == change.NewTile.TypeId)
                continue;

            // A replacement affects the roof only if it changes occupancy or blocks a different amount of light.
            if (!change.OldTile.IsEmpty && !change.NewTile.IsEmpty &&
                BlocksSunlight(change.OldTile) == BlocksSunlight(change.NewTile))
            {
                continue;
            }

            gridToWorld ??= Xform.GetWorldMatrix(grid.Owner);
            var tileCenter = Map.TileCenterToVector(grid, change.GridIndices);
            _changedWorldTiles.Add(Vector2.Transform(tileCenter, gridToWorld.Value).Floored());
        }

        UpdateMapRoofColumns(network.Comp, _changedWorldTiles);
    }

    protected void UpdateMapRoofColumns(MoonlightZMapNetworkComponent network, HashSet<Vector2i> worldTiles)
    {
        if (worldTiles.Count == 0)
            return;

        _coveredWorldTiles.Clear();

        // Re-evaluate the affected columns from the actual top level downward. This both propagates
        // removals and initializes a newly streamed lower tile from already-existing upper terrain.
        var maps = network.SortedZLevels;
        for (var mapIndex = maps.Count - 1; mapIndex >= 0; mapIndex--)
        {
            var levelMapUid = maps[mapIndex];
            if (!TryComp<MapComponent>(levelMapUid, out var mapComponent))
                continue;

            _opaqueOnLevel.Clear();

            foreach (var grid in Map.GetAllGrids(mapComponent.MapId))
            {
                if (!HasMapRoofGrid(grid.Owner) || TerminatingOrDeleted(grid.Owner) ||
                    !XformQuery.TryComp(grid.Owner, out var xform))
                {
                    continue;
                }

                _roofBatch.Clear();
                var roof = EnsureComp<RoofComponent>(grid.Owner);
                var worldToGrid = Xform.GetInvWorldMatrix(xform);

                foreach (var worldTile in worldTiles)
                {
                    // TileIndicesFor uses this same inverse transform and floors by tile size.
                    var worldCenter = new Vector2(worldTile.X + 0.5f, worldTile.Y + 0.5f);
                    var localTile = (Vector2.Transform(worldCenter, worldToGrid) / grid.Comp.TileSize).Floored();

                    var hasTile = Map.TryGetTileRef(grid.Owner, grid.Comp, localTile, out var tileRef) &&
                        !tileRef.Tile.IsEmpty;
                    var covered = hasTile && _coveredWorldTiles.Contains(worldTile);

                    // Clear stale bits for an unloaded/removed tile as part of the same batch.
                    _roofBatch.Add((localTile, covered));

                    if (hasTile && !covered && BlocksSunlight(tileRef.Tile))
                        _opaqueOnLevel.Add(worldTile);
                }

                Roof.SetRoofs((grid.Owner, grid.Comp, roof), _roofBatch);
            }

            _coveredWorldTiles.UnionWith(_opaqueOnLevel);
        }
    }

    private bool BlocksSunlight(Tile tile) => !((ContentTileDefinition) TilDefMan[tile.TypeId]).Transparent;

    private void OnGridTileChanged(
        EntityUid gridUid,
        MapGridComponent currentMapGrid,
        RoofComponent currentRoof,
        TileChangedEvent args)
    {
        if (!ZLevel.TryGetGridNetwork(gridUid, out var network))
            return;

        if (ZLevel.TryGetGridZDepth(gridUid) is not { } ownDepth)
            return;

        // Topmost first, so `covered` below only ever re-latches to true by walking downward into
        // a level with its own opaque tile — never by "seeing" a level further above.
        var below = network.Comp.Grids
            .Select(g => (Grid: g, Depth: ZLevel.TryGetGridZDepth(g)))
            .Where(x => x.Depth is { } d && d < ownDepth)
            .OrderByDescending(x => x.Depth!.Value)
            .ToList();

        if (below.Count == 0)
            return;

        foreach (var change in args.Changes)
        {
            var worldTile = ZLevel.GridTileToWorldTile(gridUid, currentMapGrid, change.GridIndices);
            var tileDef = (ContentTileDefinition)TilDefMan[change.NewTile.TypeId];
            var roovedAbove = Roof.IsRooved((gridUid, currentMapGrid, currentRoof), change.GridIndices);
            var covered = roovedAbove || !tileDef.Transparent;

            foreach (var (otherGrid, _) in below)
            {
                if (!GridQuery.TryComp(otherGrid, out var otherMapGrid))
                    continue;

                if (!TryWorldTileToLocalTile(otherGrid, otherMapGrid, worldTile, out var localTile))
                    continue;

                if (!Map.TryGetTileRef(otherGrid, otherMapGrid, localTile, out var tileRef) || tileRef.Tile.IsEmpty)
                    continue; // nothing here on this level — neither marked nor able to re-shield below

                var otherRoof = EnsureComp<RoofComponent>(otherGrid);
                Roof.SetRoof((otherGrid, otherMapGrid, otherRoof), localTile, covered);

                var otherTileDef = (ContentTileDefinition)TilDefMan[tileRef.Tile.TypeId];
                if (!otherTileDef.Transparent)
                    covered = true; // this level's own solid tile re-shields everything further down
            }
        }
    }

    /// <summary>
    /// Resolves a world tile (shared X,Y convention across Z-level maps — see
    /// <see cref="MoonlightSharedZLevelsSystem"/>'s <c>TryMove</c>) into <paramref name="grid"/>'s own local
    /// tile index. Z-levels are separate MapIds, so this deliberately tags the shared (X,Y) with
    /// <paramref name="gridUid"/>'s own MapId rather than the caller's, exploiting that convention.
    /// Non-throwing: <paramref name="gridUid"/> could have been deleted between being read out of the
    /// z-grid network and this call (e.g. a ZCollapse that ate the whole grid).
    /// </summary>
    private bool TryWorldTileToLocalTile(EntityUid gridUid, MapGridComponent grid, Vector2i worldTile, out Vector2i localTile)
    {
        localTile = default;
        if (!XformQuery.TryGetComponent(gridUid, out var xform))
            return false;

        var worldPos = new Vector2(worldTile.X + 0.5f, worldTile.Y + 0.5f);
        localTile = Map.TileIndicesFor(gridUid, grid, new MapCoordinates(worldPos, xform.MapID));
        return true;
    }
}
