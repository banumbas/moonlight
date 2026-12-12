using System.Numerics;
using Content.Server._Moonlight.Station;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Profiling;
using Robust.Shared.Utility;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly Tile?[] _chunkBiomeTiles = new Tile?[ChunkSize * ChunkSize];
    private readonly Dictionary<Vector2i, ulong> _moonlightViewerCellMasks = new();
    private readonly List<Vector2i> _moonlightViewerCellChunks = new();

    private void MaterializeMoonlightBiomeCell(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        MoonlightBiomeStreamingComponent streaming,
        Vector2i tile)
    {
        var chunk = SharedMapSystem.GetChunkIndices(tile, ChunkSize) * ChunkSize;
        var local = tile - chunk;
        var cellIndex = local.X * ChunkSize + local.Y;
        var bit = 1UL << cellIndex;

        streaming.PendingUnloads.Remove(chunk);
        streaming.CachedZChunks.Remove(chunk);
        streaming.CachedAdjacentPrefetchChunks.Remove(chunk);

        if (streaming.PartialUnloads.TryGetValue(chunk, out var unloading))
        {
            unloading.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
            RestoreMoonlightUnload(
                biome,
                gridUid,
                grid,
                chunk,
                biome.Seed,
                streaming,
                unloading,
                1,
                tile,
                false);

            if (streaming.PartialUnloads.ContainsKey(chunk))
            {
                if (unloading.WasPartial &&
                    unloading.PartialCursor <= cellIndex &&
                    (unloading.PriorityCells & bit) == 0)
                {
                    LoadChunkCells(biome, gridUid, grid, chunk, biome.Seed, cellIndex, 1);
                    unloading.PriorityCells |= bit;
                    unloading.MaterializedCells |= bit;
                }

                RearmUnload();
                return;
            }
        }

        if (biome.LoadedChunks.Contains(chunk))
        {
            RearmUnload();
            return;
        }

        streaming.PartialLoads.TryAdd(chunk, 0);
        var generated = streaming.PriorityLoadedCells.GetValueOrDefault(chunk);
        if (streaming.PartialLoads[chunk] > cellIndex || (generated & bit) != 0)
        {
            RearmUnload();
            return;
        }

        LoadChunkCells(biome, gridUid, grid, chunk, biome.Seed, cellIndex, 1);
        streaming.PriorityLoadedCells[chunk] = generated | bit;
        streaming.MaterializedCells[chunk] = streaming.MaterializedCells.GetValueOrDefault(chunk) | bit;
        RearmUnload();

        void RearmUnload()
        {
            streaming.PendingUnloads[chunk] = GetMoonlightUnloadDeadline(streaming, chunk);
        }
    }

    private void LoadMoonlightViewerChunks(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        int seed,
        MoonlightBiomeStreamingComponent streaming)
    {
        _moonlightViewerCellMasks.Clear();
        foreach (var cell in streaming.ViewerCells)
        {
            var chunk = SharedMapSystem.GetChunkIndices(cell, ChunkSize) * ChunkSize;
            var local = cell - chunk;
            var cellIndex = local.X * ChunkSize + local.Y;
            var bit = 1UL << cellIndex;

            if (streaming.PartialUnloads.TryGetValue(chunk, out var unloading))
            {
                unloading.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
                RestoreMoonlightUnload(
                    biome,
                    gridUid,
                    grid,
                    chunk,
                    seed,
                    streaming,
                    unloading,
                    1,
                    cell);

                if (streaming.PartialUnloads.ContainsKey(chunk))
                {
                    if (unloading.WasPartial &&
                        unloading.PartialCursor <= cellIndex &&
                        (unloading.PriorityCells & bit) == 0)
                    {
                        using (_moonlightProfiler.Value("MoonlightBiome.UrgentLoad"))
                            LoadChunkCells(biome, gridUid, grid, chunk, seed, cellIndex, 1);
                        unloading.PriorityCells |= bit;
                        unloading.MaterializedCells |= bit;
                    }

                    continue;
                }
            }

            if (biome.LoadedChunks.Contains(chunk))
            {
                streaming.PartialLoads.Remove(chunk);
                streaming.PriorityLoadedCells.Remove(chunk);
                streaming.MaterializedCells.Remove(chunk);
                continue;
            }

            streaming.PartialLoads.TryAdd(chunk, 0);
            var generated = streaming.PriorityLoadedCells.GetValueOrDefault(chunk);
            if (streaming.PartialLoads[chunk] > cellIndex || (generated & bit) != 0)
                continue;

            _moonlightViewerCellMasks[chunk] = _moonlightViewerCellMasks.GetValueOrDefault(chunk) | bit;
        }

        _moonlightViewerCellChunks.Clear();
        _moonlightViewerCellChunks.AddRange(_moonlightViewerCellMasks.Keys);
        _moonlightViewerCellChunks.Sort(CompareMoonlightChunks);
        if (_moonlightViewerCellChunks.Count == 0)
            return;

        using (_moonlightProfiler.Value("MoonlightBiome.UrgentBatch"))
        {
            foreach (var chunk in _moonlightViewerCellChunks)
            {
                var pending = _moonlightViewerCellMasks[chunk];
                var generated = streaming.PriorityLoadedCells.GetValueOrDefault(chunk);
                while (pending != 0)
                {
                    var start = BitOperations.TrailingZeroCount(pending);
                    var end = start + 1;
                    while (end < MoonlightChunkCells && (pending & (1UL << end)) != 0)
                        end++;

                    using (_moonlightProfiler.Value("MoonlightBiome.UrgentLoad"))
                        LoadChunkCells(biome, gridUid, grid, chunk, seed, start, end - start);

                    var length = end - start;
                    var run = length == MoonlightChunkCells
                        ? ulong.MaxValue
                        : ((1UL << length) - 1UL) << start;
                    generated |= run;
                    pending &= ~run;
                }

                streaming.PriorityLoadedCells[chunk] = generated;
                streaming.MaterializedCells[chunk] =
                    streaming.MaterializedCells.GetValueOrDefault(chunk) | generated;
            }
        }
    }

    private void LoadMoonlightBackgroundChunks(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        int seed,
        MoonlightBiomeStreamingComponent streaming,
        bool includeAdjacentPrefetch)
    {
        var unloadPressure = MoonlightBiomeHasUnloadPressure(streaming);
        var entitySpawnLimit = GetMoonlightBackgroundEntitySpawnLimit(gridUid, streaming);

        var loadSlots = Math.Clamp(streaming.BackgroundChunksPerTick, 0, MaxMoonlightBackgroundChunksPerTick);
        if (loadSlots == 0 && streaming.PartialLoads.Count > 0)
            loadSlots = 1;
        if (loadSlots == 0)
            return;

        var cellsPerSlice = Math.Clamp(streaming.BackgroundCellsPerSlice, 1, MoonlightChunkCells);
        for (var slot = 0; slot < loadSlots; slot++)
        {
            if (MoonlightBiomeLoadsEntities(gridUid) &&
                _moonlightBackgroundEntitySpawns >= entitySpawnLimit)
            {
                break;
            }

            Vector2i chunk;
            bool continuation;
            if (MoonlightStreamingBudgetExpired())
            {
                if (_moonlightForcedProgressUsed ||
                    !(unloadPressure
                        ? TrySelectMoonlightActivePartialLoad(
                            biome,
                            streaming,
                            out chunk,
                            true,
                            false)
                        : _moonlightStreamingWorkBudget > TimeSpan.Zero
                            ? TrySelectMoonlightBackgroundChunk(biome, streaming, out chunk, false)
                            : TrySelectMoonlightActivePartialLoad(biome, streaming, out chunk, false, false)))
                {
                    break;
                }

                continuation = streaming.PartialLoads.ContainsKey(chunk);
            }
            else
            {
                if (unloadPressure
                        ? !TrySelectMoonlightActivePartialLoad(
                            biome,
                            streaming,
                            out chunk,
                            includeAdjacentPrefetch: includeAdjacentPrefetch)
                        : !TrySelectMoonlightBackgroundChunk(
                            biome,
                            streaming,
                            out chunk,
                            includeAdjacentPrefetch))
                {
                    break;
                }

                continuation = streaming.PartialLoads.ContainsKey(chunk);
            }

            if (!TryBeginMoonlightBoundedOperation(continuation || unloadPressure || MoonlightStreamingBudgetExpired()))
                break;

            if (!continuation)
                streaming.PartialLoads.Add(chunk, 0);

            if (biome.LoadedChunks.Contains(chunk))
            {
                streaming.PartialLoads.Remove(chunk);
                streaming.PriorityLoadedCells.Remove(chunk);
                streaming.MaterializedCells.Remove(chunk);
                continue;
            }

            if (biome.PendingMarkers.ContainsKey(chunk))
            {
                var remainingSpawns = entitySpawnLimit - _moonlightBackgroundEntitySpawns;
                if (remainingSpawns <= 0)
                    break;

                using (_moonlightProfiler.Value("MoonlightBiome.MarkerNodeSlice"))
                {
                    var processed = LoadChunkMarkerNodes(
                        biome,
                        gridUid,
                        grid,
                        chunk,
                        seed,
                        Math.Min(
                            remainingSpawns,
                            Math.Clamp(streaming.MarkerNodesPerSlice, 1, MoonlightChunkCells)));
                    RecordMoonlightBackgroundEntitySpawns(gridUid, processed);
                }

                if (MoonlightStreamingBudgetExpired())
                    _moonlightForcedProgressUsed = true;

                continue;
            }

            var previousCell = Math.Clamp(streaming.PartialLoads[chunk], 0, MoonlightChunkCells);
            var nextCell = previousCell;
            var scheduledEnd = Math.Min(MoonlightChunkCells, previousCell + cellsPerSlice);
            using (_moonlightProfiler.Value("MoonlightBiome.BackgroundSlice"))
            {
                nextCell = LoadChunkCells(
                    biome,
                    gridUid,
                    grid,
                    chunk,
                    seed,
                    nextCell,
                    cellsPerSlice,
                    stopWhenMoonlightBudgetExpires: !MoonlightStreamingBudgetExpired(),
                    moonlightEntitySpawnLimit: entitySpawnLimit,
                    completedCells: streaming.PriorityLoadedCells.GetValueOrDefault(chunk));
            }

            if (MoonlightStreamingBudgetExpired())
                _moonlightForcedProgressUsed = true;

            streaming.MaterializedCells[chunk] =
                streaming.MaterializedCells.GetValueOrDefault(chunk) |
                MoonlightCellMask(previousCell, scheduledEnd);

            if (nextCell < MoonlightChunkCells)
            {
                streaming.PartialLoads[chunk] = nextCell;
                if (streaming.PriorityLoadedCells.TryGetValue(chunk, out var priority))
                {
                    var sequential = nextCell == 0 ? 0UL : (1UL << nextCell) - 1UL;
                    priority &= ~sequential;
                    if (priority == 0)
                        streaming.PriorityLoadedCells.Remove(chunk);
                    else
                        streaming.PriorityLoadedCells[chunk] = priority;
                }

                if (nextCell == previousCell &&
                    _moonlightBackgroundEntitySpawns >= entitySpawnLimit)
                {
                    break;
                }
                continue;
            }

            streaming.PartialLoads.Remove(chunk);
            streaming.PriorityLoadedCells.Remove(chunk);
            streaming.MaterializedCells.Remove(chunk);
            if (biome.LoadedChunks.Add(chunk))
                InvalidateMoonlightOpeningScansForChunk(streaming, chunk);
        }
    }

    private bool TrySelectMoonlightBackgroundChunk(
        BiomeComponent biome,
        MoonlightBiomeStreamingComponent streaming,
        out Vector2i chunk,
        bool includeAdjacentPrefetch = true)
    {
        var active = _activeChunks[biome];

        chunk = default;
        var viewers = streaming.ViewerCenters;
        if (viewers.Count > 0)
        {
            var viewerIndex = Math.Abs(streaming.ViewerCursor % viewers.Count);
            var viewer = viewers[viewerIndex];
            var found = false;
            var distance = float.MaxValue;

            foreach (var candidate in active)
            {
                if (biome.LoadedChunks.Contains(candidate) ||
                    !includeAdjacentPrefetch && streaming.AdjacentPrefetchChunks.Contains(candidate) ||
                    streaming.ViewerChunks.Contains(candidate) && !streaming.PartialLoads.ContainsKey(candidate) ||
                    streaming.PartialUnloads.ContainsKey(candidate))
                {
                    continue;
                }

                var delta = candidate - viewer;
                var candidateDistance = (float) delta.X * delta.X + (float) delta.Y * delta.Y;
                if (found && (candidateDistance > distance ||
                    candidateDistance.Equals(distance) && CompareMoonlightChunks(candidate, chunk) >= 0))
                {
                    continue;
                }

                chunk = candidate;
                distance = candidateDistance;
                found = true;
            }

            if (found)
            {
                streaming.ViewerCursor = (viewerIndex + 1) % viewers.Count;
                return true;
            }
        }

        var foundPartial = false;
        chunk = default;
        foreach (var candidate in streaming.PartialLoads.Keys)
        {
            if (!active.Contains(candidate) ||
                !includeAdjacentPrefetch && streaming.AdjacentPrefetchChunks.Contains(candidate) ||
                foundPartial && CompareMoonlightChunks(candidate, chunk) >= 0)
            {
                continue;
            }

            chunk = candidate;
            foundPartial = true;
        }

        return foundPartial;
    }

    /// <summary>
    /// Selects an already-started active chunk without walking the much larger active view range.
    /// This is used only for the single globally forced continuation after the shared deadline.
    /// </summary>
    private bool TrySelectMoonlightActivePartialLoad(
        BiomeComponent biome,
        MoonlightBiomeStreamingComponent streaming,
        out Vector2i chunk,
        bool includePriorityOnly = true,
        bool includeAdjacentPrefetch = true)
    {
        var active = _activeChunks[biome];
        var viewers = streaming.ViewerCenters;
        var viewerIndex = viewers.Count == 0
            ? -1
            : Math.Abs(streaming.ViewerCursor % viewers.Count);
        var viewer = viewerIndex < 0 ? default : viewers[viewerIndex];
        var found = false;
        var distance = float.MaxValue;
        chunk = default;

        foreach (var candidate in streaming.PartialLoads.Keys)
        {
            if (!active.Contains(candidate) ||
                (!includePriorityOnly &&
                 streaming.PartialLoads[candidate] == 0 &&
                 streaming.PriorityLoadedCells.GetValueOrDefault(candidate) != 0) ||
                !includeAdjacentPrefetch && streaming.AdjacentPrefetchChunks.Contains(candidate) ||
                biome.LoadedChunks.Contains(candidate) ||
                streaming.PartialUnloads.ContainsKey(candidate))
            {
                continue;
            }

            if (viewerIndex < 0)
            {
                if (found && CompareMoonlightChunks(candidate, chunk) >= 0)
                    continue;
            }
            else
            {
                var delta = candidate - viewer;
                var candidateDistance = (float) delta.X * delta.X + (float) delta.Y * delta.Y;
                if (found && (candidateDistance > distance ||
                    candidateDistance.Equals(distance) && CompareMoonlightChunks(candidate, chunk) >= 0))
                {
                    continue;
                }

                distance = candidateDistance;
            }

            chunk = candidate;
            found = true;
        }

        if (found && viewerIndex >= 0)
            streaming.ViewerCursor = (viewerIndex + 1) % viewers.Count;

        return found;
    }

    /// <summary>
    /// Loads a contiguous range of cells in a biome chunk. Moonlight background streaming uses
    /// this to keep a single 8x8 wall chunk from monopolizing one server tick.
    /// </summary>
    private int LoadChunkCells(
        BiomeComponent component,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        int seed,
        int startCell,
        int cellCount,
        bool stopWhenMoonlightBudgetExpires = false,
        int moonlightEntitySpawnLimit = int.MaxValue,
        ulong completedCells = 0)
    {
        var totalCells = ChunkSize * ChunkSize;
        startCell = Math.Clamp(startCell, 0, totalCells);
        var endCell = Math.Min(totalCells, startCell + Math.Clamp(cellCount, 0, totalCells));
        if (startCell >= endCell)
            return startCell;

        component.ModifiedTiles.TryGetValue(chunk, out var modified);
        var loadsEntities = MoonlightBiomeLoadsEntities(gridUid);
        if (loadsEntities)
            Array.Clear(_chunkBiomeTiles, startCell, endCell - startCell);

        _tiles.Clear();
        var appliedTiles = false;

        using (_moonlightProfiler.Value("MoonlightBiome.TileSlice"))
        {
            for (var cell = startCell; cell < endCell; cell++)
            {
                if ((completedCells & (1UL << cell)) != 0)
                    continue;

                var x = cell / ChunkSize;
                var y = cell % ChunkSize;
                var indices = new Vector2i(x + chunk.X, y + chunk.Y);

                if (modified?.Contains(indices) == true)
                    continue;

                if (_mapSystem.TryGetTileRef(gridUid, grid, indices, out var tileRef) && !tileRef.Tile.IsEmpty)
                    continue;

                if (!TryGetTile(indices, component.Layers, seed, (gridUid, grid), out var biomeTile))
                    continue;

                if (loadsEntities)
                    _chunkBiomeTiles[cell] = biomeTile.Value;
                if (!biomeTile.Value.IsEmpty)
                    _tiles.Add((indices, biomeTile.Value));
            }

            appliedTiles = _tiles.Count > 0;
            if (appliedTiles)
            {
                using (_moonlightProfiler.Value("MoonlightBiome.TileApply"))
                    SetMoonlightBiomeTiles(gridUid, grid, _tiles);
                _tiles.Clear();
            }
        }

        if (stopWhenMoonlightBudgetExpires && appliedTiles && MoonlightStreamingBudgetExpired())
            return startCell;

        var processedEnd = endCell;
        if (loadsEntities)
        {
            using (_moonlightProfiler.Value("MoonlightBiome.EntitySlice"))
            {
                component.LoadedEntities.TryGetValue(chunk, out var loadedEntities);
                processedEnd = startCell;

                for (var cell = startCell; cell < endCell; cell++)
                {
                    if ((completedCells & (1UL << cell)) != 0)
                        goto CellComplete;

                    var x = cell / ChunkSize;
                    var y = cell % ChunkSize;
                    var indices = new Vector2i(x + chunk.X, y + chunk.Y);

                    if (modified?.Contains(indices) == true)
                        goto CellComplete;

                    if (loadedEntities != null && loadedEntities.ContainsValue(indices))
                        goto CellComplete;

                    var biomeTile = _chunkBiomeTiles[cell];
                    var hasEntity = biomeTile is { } tile
                        ? TryGetEntity(indices, component.Layers, tile, seed, (gridUid, grid), out var entPrototype)
                        : TryGetEntity(indices, component, (gridUid, grid), out entPrototype);
                    if (!hasEntity || entPrototype == null)
                        goto CellComplete;

                    var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, indices);
                    if (anchored.MoveNext(out _))
                        goto CellComplete;

                    if (_moonlightBackgroundEntitySpawns >= moonlightEntitySpawnLimit)
                    {
                        break;
                    }

                    using (_moonlightProfiler.Value("MoonlightBiome.EntitySpawn"))
                        loadedEntities = SpawnMoonlightBiomeEntity(
                            entPrototype,
                            gridUid,
                            grid,
                            indices,
                            loadedEntities);
                    if (moonlightEntitySpawnLimit != int.MaxValue)
                        RecordMoonlightBackgroundEntitySpawns(gridUid, 1);

                    if (loadedEntities != null)
                        component.LoadedEntities[chunk] = loadedEntities;

                    CellComplete:
                    processedEnd = cell + 1;
                    if (stopWhenMoonlightBudgetExpires && MoonlightStreamingBudgetExpired())
                        break;
                }
            }
        }

        if (MoonlightBiomeLoadsDecals(gridUid))
        {
            using (_moonlightProfiler.Value("MoonlightBiome.DecalSlice"))
            {
                component.LoadedDecals.TryGetValue(chunk, out var loadedDecals);

                for (var cell = startCell; cell < processedEnd; cell++)
                {
                    if ((completedCells & (1UL << cell)) != 0)
                        continue;

                    var x = cell / ChunkSize;
                    var y = cell % ChunkSize;
                    var indices = new Vector2i(x + chunk.X, y + chunk.Y);

                    if (modified?.Contains(indices) == true)
                        continue;

                    if (loadedDecals != null && loadedDecals.ContainsValue(indices))
                        continue;

                    var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, indices);

                    if (anchored.MoveNext(out _) || !TryGetDecals(indices, component.Layers, seed, (gridUid, grid), out var decals))
                        continue;

                    foreach (var decal in decals)
                    {
                        if (!_decals.TryAddDecal(decal.ID, new EntityCoordinates(gridUid, decal.Position), out var dec))
                            continue;

                        if (loadedDecals == null)
                        {
                            loadedDecals = new Dictionary<uint, Vector2i>();
                            component.LoadedDecals.Add(chunk, loadedDecals);
                        }
                        loadedDecals.Add(dec, indices);
                    }
                }
            }
        }

        return processedEnd;
    }
}
