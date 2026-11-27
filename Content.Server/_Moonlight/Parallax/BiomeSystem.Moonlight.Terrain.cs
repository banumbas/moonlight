using Robust.Shared.Map;
using Robust.Shared.Map.Components;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly HashSet<EntityUid> _moonlightBiomeTileWrites = new();

    private void SetMoonlightBiomeTile(
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i indices,
        Tile tile)
    {
        var ownsWriteGuard = _moonlightBiomeTileWrites.Add(gridUid);
        try
        {
            _mapSystem.SetTile(gridUid, grid, indices, tile);
        }
        finally
        {
            if (ownsWriteGuard)
                _moonlightBiomeTileWrites.Remove(gridUid);
        }
    }

    private void SetMoonlightBiomeTiles(
        EntityUid gridUid,
        MapGridComponent grid,
        List<(Vector2i Index, Tile Tile)> tiles)
    {
        var ownsWriteGuard = _moonlightBiomeTileWrites.Add(gridUid);
        try
        {
            _mapSystem.SetTiles(gridUid, grid, tiles);
        }
        finally
        {
            if (ownsWriteGuard)
                _moonlightBiomeTileWrites.Remove(gridUid);
        }
    }
}
