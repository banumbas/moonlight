using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Content.Server._Moonlight.Planet;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Tiles;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly HashSet<EntityUid> _moonlightBiomeTileWrites = new();
    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _moonlightBiomeGridsByMap = new();

    private void OnMoonlightBiomeStartup(Entity<BiomeComponent> ent, ref ComponentStartup args)
    {
        AddMoonlightBiomeGrid(ent, Transform(ent).MapUid);

        if (_moonlightStreamingQuery.TryComp(ent.Owner, out var streaming))
            ProtectStreamingTerrain(ent.Owner, streaming);
    }

    private void OnMoonlightBiomeShutdown(Entity<BiomeComponent> ent, ref ComponentShutdown args)
    {
        RemoveMoonlightBiomeGrid(ent, Transform(ent).MapUid);

        if (_moonlightStreamingQuery.TryComp(ent.Owner, out var streaming))
            RestoreTerrainSplitting(ent.Owner, streaming);
    }

    private void OnMoonlightStreamingStartup(Entity<MoonlightBiomeStreamingComponent> ent, ref ComponentStartup args)
    {
        if (_biomeQuery.HasComponent(ent))
            ProtectStreamingTerrain(ent.Owner, ent.Comp);
    }

    private void OnMoonlightStreamingShutdown(Entity<MoonlightBiomeStreamingComponent> ent, ref ComponentShutdown args)
    {
        RestoreTerrainSplitting(ent.Owner, ent.Comp);
    }

    private void ProtectStreamingTerrain(EntityUid uid, MoonlightBiomeStreamingComponent streaming)
    {
        // Gaps between loaded chunks would split terrain away from its biome data.
        if (HasComp<MapComponent>(uid) || !TryComp<MapGridComponent>(uid, out var grid) || !grid.CanSplit)
            return;

        streaming.RestoreGridSplitting = true;
        grid.CanSplit = false;
    }

    private void RestoreTerrainSplitting(EntityUid uid, MoonlightBiomeStreamingComponent streaming)
    {
        if (!streaming.RestoreGridSplitting)
            return;

        streaming.RestoreGridSplitting = false;
        if (TryComp<MapGridComponent>(uid, out var grid))
            grid.CanSplit = true;
    }

    private void OnMoonlightBiomeParentChanged(Entity<BiomeComponent> ent, ref EntParentChangedMessage args)
    {
        var newMap = args.Transform.MapUid;
        if (newMap == args.OldMapId)
            return;

        RemoveMoonlightBiomeGrid(ent, args.OldMapId);
        if (ent.Comp.LifeStage is ComponentLifeStage.Starting or ComponentLifeStage.Running)
            AddMoonlightBiomeGrid(ent, newMap);
    }

    private void OnMoonlightPrepareFloorPlacement(Entity<BiomeComponent> ent, ref MoonlightPrepareFloorPlacementEvent args)
    {
        if (!_moonlightStreamingQuery.TryComp(ent.Owner, out var streaming) ||
            !TryComp<MapGridComponent>(ent.Owner, out var grid))
        {
            return;
        }

        var chunk = SharedMapSystem.GetChunkIndices(args.Tile, ChunkSize) * ChunkSize;
        if (ent.Comp.LoadedChunks.Contains(chunk) || !HasProceduralFloor(ent.Owner, grid, ent.Comp, args.Tile))
            return;

        MaterializeMoonlightBiomeCell(ent.Comp, ent.Owner, grid, streaming, args.Tile);
    }

    internal bool MoonlightHasUnloadedFloor(EntityUid mapUid, Vector2 worldPos)
    {
        if (_biomeQuery.TryComp(mapUid, out var mapBiome) && TryComp<MapGridComponent>(mapUid, out var mapGrid))
            return HasProceduralFloor(mapUid, mapGrid, mapBiome, _mapSystem.WorldToTile(mapUid, mapGrid, worldPos));

        if (!_moonlightBiomeGridsByMap.TryGetValue(mapUid, out var terrainGrids))
            return false;

        foreach (var gridUid in terrainGrids)
        {
            if (_biomeQuery.TryComp(gridUid, out var biome) && TryComp<MapGridComponent>(gridUid, out var grid) &&
                HasProceduralFloor(gridUid, grid, biome, _mapSystem.WorldToTile(gridUid, grid, worldPos)))
                return true;
        }

        return false;
    }

    private void AddMoonlightBiomeGrid(EntityUid gridUid, EntityUid? mapUid)
    {
        // A map grid is found directly through its own biome component.
        if (mapUid is { } map && gridUid != map)
            _moonlightBiomeGridsByMap.GetOrNew(map).Add(gridUid);
    }

    private void RemoveMoonlightBiomeGrid(EntityUid gridUid, EntityUid? mapUid)
    {
        if (mapUid is { } map && _moonlightBiomeGridsByMap.TryGetValue(map, out var grids) &&
            grids.Remove(gridUid) && grids.Count == 0)
        {
            _moonlightBiomeGridsByMap.Remove(map);
        }
    }

    private bool HasProceduralFloor(EntityUid gridUid, MapGridComponent grid, BiomeComponent biome, Vector2i tile)
    {
        return TryGetMoonlightProceduralTile((gridUid, grid), biome, tile, out var predicted) && !predicted.Value.IsEmpty;
    }

    /// <summary>Samples natural terrain without materializing it or replacing player edits.</summary>
    internal bool TryGetMoonlightProceduralTile(
        Entity<MapGridComponent> grid,
        Vector2i tile,
        [NotNullWhen(true)] out Tile? predicted)
    {
        predicted = null;
        return _biomeQuery.TryComp(grid, out var biome) && TryGetMoonlightProceduralTile(grid, biome, tile, out predicted);
    }

    private bool TryGetMoonlightProceduralTile(
        Entity<MapGridComponent> grid,
        BiomeComponent biome,
        Vector2i tile,
        [NotNullWhen(true)] out Tile? predicted)
    {
        predicted = null;
        if (!biome.Enabled)
            return false;

        var chunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
        if (biome.ModifiedTiles.TryGetValue(chunk, out var modified) && modified.Contains(tile))
            return false;

        return TryGetTile(tile, biome.Layers, biome.Seed, grid, out predicted);
    }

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
