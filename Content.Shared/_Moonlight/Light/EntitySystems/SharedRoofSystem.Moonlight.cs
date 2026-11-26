// Namespace does not match folder structure
#pragma warning disable IDE0130
using System.Diagnostics.Contracts;
using System.Numerics;
using Content.Shared.Light.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared.Light.EntitySystems;

public abstract partial class SharedRoofSystem
{
    [Dependency] private SharedTransformSystem _roofTransform = default!;
    [Dependency] private SharedContainerSystem _roofContainers = default!;
    [Dependency] private EntityQuery<TransformComponent> _roofTransformQuery = default!;

    /// <summary>
    /// Uses the original roof check when candidates may be present; otherwise only the tile mask
    /// can contribute. The two-argument API retains its upstream signature and exact entity lookup.
    /// </summary>
    [Pure]
    public bool IsRooved(Entity<MapGridComponent, RoofComponent> grid, Vector2i index, bool checkEntities)
    {
        return checkEntities ? IsRooved(grid, index) : HasMoonlightTileRoof(grid.Comp2, index);
    }

    /// <summary>
    /// Gets the original roof color, skipping entity lookups only for cells excluded by a batch's
    /// conservative candidate set.
    /// </summary>
    [Pure]
    public Color? GetColor(Entity<MapGridComponent, RoofComponent> grid, Vector2i index, bool checkEntities)
    {
        return checkEntities
            ? GetColor(grid, index)
            : HasMoonlightTileRoof(grid.Comp2, index) ? grid.Comp2.Color : null;
    }

    /// <summary>
    /// Builds a conservative set of cells that may contain enabled roof entities for one grid
    /// render pass. Call again for each pass: colors, enabled states, fixtures and transforms may
    /// change between frames. The original per-cell lookup still determines exact intersections.
    /// </summary>
    public void GetRoofEntityTiles(Entity<MapGridComponent> grid, Box2 localBounds, HashSet<Vector2i> tiles)
    {
        tiles.Clear();
        _roofSet.Clear();
        _lookup.GetLocalEntitiesIntersecting(grid.Owner, localBounds, _roofSet);
        var inverse = _roofTransform.GetInvWorldMatrix(grid.Owner);
        var tileSize = grid.Comp.TileSize;
        var minimum = (localBounds.BottomLeft / tileSize).Floored();
        var maximum = (localBounds.TopRight / tileSize).Floored();

        foreach (var entity in _roofSet)
        {
            if (!entity.Comp.Enabled)
                continue;

            // Include the whole fixture, rather than only its anchor cell. A large or rotated
            // roof can cover cells whose centers are far from its transform origin.
            var boundsEntity = entity.Owner;
            var xform = _roofTransformQuery.GetComponent(boundsEntity);
            // Lookup's Contained flag adds descendant roofs when their outer container overlaps
            // the query, regardless of the descendant's own offset, rotation or fixtures.
            if (_roofContainers.TryGetOuterContainer(boundsEntity, xform, out var container))
                boundsEntity = container.Owner;

            var bounds = inverse.TransformBox(_lookup.GetWorldAABB(boundsEntity));
            var origin = Vector2.Transform(_roofTransform.GetWorldPosition(boundsEntity), inverse);
            bounds = bounds.Union(new Box2(origin, origin));
            var lower = Vector2i.ComponentMax((bounds.BottomLeft / tileSize).Floored(), minimum);
            var upper = Vector2i.ComponentMin((bounds.TopRight / tileSize).Floored(), maximum);

            for (var x = lower.X; x <= upper.X; x++)
            for (var y = lower.Y; y <= upper.Y; y++)
                tiles.Add(new Vector2i(x, y));
        }
    }

    /// <summary>
    /// Checks a conservative local area once before drawing a batch of tiles. If it contains no
    /// enabled roof entities, GetColor can use only the tile masks throughout that area.
    /// </summary>
    public bool HasRoofEntities(EntityUid gridUid, Box2 localBounds)
    {
        _roofSet.Clear();
        _lookup.GetLocalEntitiesIntersecting(gridUid, localBounds, _roofSet);
        foreach (var entity in _roofSet)
        {
            if (entity.Comp.Enabled)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Applies multiple roof-bit changes while dirtying the networked component at most once.
    /// This is intended for streamed/generated tile batches.
    /// </summary>
    public void SetRoofs(
        Entity<MapGridComponent?, RoofComponent?> grid,
        IReadOnlyList<(Vector2i Index, bool Value)> changes)
    {
        if (changes.Count == 0 || !Resolve(grid, ref grid.Comp1, ref grid.Comp2, false))
            return;

        var roof = grid.Comp2;
        var changed = false;

        foreach (var (index, value) in changes)
        {
            var chunkOrigin = SharedMapSystem.GetChunkIndices(index, RoofComponent.ChunkSize);
            roof.Data.TryGetValue(chunkOrigin, out var chunkData);

            var chunkRelative = SharedMapSystem.GetChunkRelative(index, RoofComponent.ChunkSize);
            var bitFlag = (ulong) 1 << (chunkRelative.X + chunkRelative.Y * RoofComponent.ChunkSize);
            var newChunkData = value ? chunkData | bitFlag : chunkData & ~bitFlag;

            if (newChunkData == chunkData)
                continue;

            SetMoonlightRoofChunk(roof, chunkOrigin, newChunkData);

            changed = true;
        }

        if (changed)
            Dirty(grid.Owner, roof);
    }

    private static bool HasMoonlightTileRoof(RoofComponent roof, Vector2i index)
    {
        var chunkOrigin = SharedMapSystem.GetChunkIndices(index, RoofComponent.ChunkSize);
        var relative = SharedMapSystem.GetChunkRelative(index, RoofComponent.ChunkSize);
        var bit = 1UL << (relative.X + relative.Y * RoofComponent.ChunkSize);
        return roof.Data.TryGetValue(chunkOrigin, out var mask) && (mask & bit) == bit;
    }

    private static void SetMoonlightRoofChunk(RoofComponent roof, Vector2i chunkOrigin, ulong chunkData)
    {
        // Empty masks carry no information and otherwise accumulate as streamed chunks unload.
        if (chunkData == 0)
            roof.Data.Remove(chunkOrigin);
        else
            roof.Data[chunkOrigin] = chunkData;
    }
}
