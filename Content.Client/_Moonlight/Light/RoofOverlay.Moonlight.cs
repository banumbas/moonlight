using System.Runtime.InteropServices;
using Content.Shared.Light.Components;
using Robust.Client.Graphics;
using Robust.Shared.Map.Components;

// Namespace does not match folder structure
#pragma warning disable IDE0130
namespace Content.Client.Light;

public sealed partial class RoofOverlay
{
    private readonly HashSet<Vector2i> _moonlightRoofEntityTiles = new();
    private readonly List<WorldRect> _moonlightRoofRects = new();

    private void PrepareMoonlightRoofEntities(Entity<MapGridComponent> grid, Box2Rotated bounds)
    {
        // Include full boundary tiles selected by the rotated viewport. Entity candidates are
        // conservative; GetColor retains the exact per-tile intersection and color checks.
        var localBounds = _xformSystem.GetInvWorldMatrix(grid.Owner)
            .TransformBox(bounds.CalcBoundingBox()).Enlarged(grid.Comp.TileSize);
        _roof.GetRoofEntityTiles(grid, localBounds, _moonlightRoofEntityTiles);
    }

    private Color? GetMoonlightRoofColor(Entity<MapGridComponent, RoofComponent> grid, Vector2i index)
    {
        return _roof.GetColor(grid, index, _moonlightRoofEntityTiles.Contains(index));
    }

    private void FlushMoonlightRoofBatch(DrawingHandleWorld handle)
    {
        handle.DrawRects(CollectionsMarshal.AsSpan(_moonlightRoofRects));
    }
}
