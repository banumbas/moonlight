using System.Diagnostics.CodeAnalysis;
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
    private readonly List<Vector2i> _unloadChunks = new();
    private readonly List<(Vector2i, Tile)> _unloadTiles = new(ChunkSize * ChunkSize);
    private readonly List<(EntityUid Entity, Vector2i Tile)> _moonlightUnloadEntities = new(ChunkSize * ChunkSize);
    private readonly List<Vector2i> _moonlightRestoreCells = new(ChunkSize * ChunkSize);
    private readonly List<Vector2i> _moonlightStaleUnloadChunks = new();
    private readonly HashSet<Vector2i> _moonlightRearmedUnloadChunks = new();
    private const int MaxMoonlightPressureUnloadScan = MoonlightChunkCells;

    /// <summary>
    /// Advances a Moonlight chunk teardown by one bounded operation. Entity comparison and entity
    /// deletion are the expensive part and are sliced; decal/tile finalization is kept as its own
    /// operation so it cannot be added to the last entity slice in the same tick.
    /// </summary>
    private void UnloadMoonlightChunks(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        int seed,
        MoonlightBiomeStreamingComponent streaming)
    {
        var active = _activeChunks[biome];
        _moonlightRearmedUnloadChunks.Clear();
        PruneMoonlightZLevelCache(streaming);
        var unloadEntityLimit = Math.Min(
            _moonlightUnloadEntityLimit,
            _moonlightUnloadEntitiesProcessed +
            Math.Clamp(streaming.UnloadEntitiesPerTick, 1, MaxMoonlightUnloadEntitiesPerTick));

        using (_moonlightProfiler.Value("MoonlightBiome.UnloadDiscover"))
        {
            if (!streaming.UnloadTrackingInitialized)
            {
                foreach (var chunk in biome.LoadedChunks)
                {
                    if (!IsMoonlightChunkRetained(active, streaming, chunk))
                        streaming.PendingUnloads.TryAdd(chunk, GetMoonlightUnloadDeadline(streaming, chunk));
                }

                foreach (var chunk in streaming.PartialLoads.Keys)
                {
                    if (!IsMoonlightChunkRetained(active, streaming, chunk))
                        streaming.PendingUnloads.TryAdd(chunk, GetMoonlightUnloadDeadline(streaming, chunk));
                }

                streaming.UnloadTrackingInitialized = true;
            }
            else
            {
                foreach (var chunk in streaming.PreviousActiveChunks)
                {
                    if (IsMoonlightChunkRetained(active, streaming, chunk) ||
                        !biome.LoadedChunks.Contains(chunk) && !streaming.PartialLoads.ContainsKey(chunk))
                    {
                        continue;
                    }

                    streaming.PendingUnloads.TryAdd(chunk, GetMoonlightUnloadDeadline(streaming, chunk));
                }
            }

            foreach (var chunk in active)
            {
                streaming.PendingUnloads.Remove(chunk);
                streaming.CachedZChunks.Remove(chunk);
                streaming.CachedAdjacentPrefetchChunks.Remove(chunk);
                if (streaming.PartialUnloads.TryGetValue(chunk, out var partial))
                    partial.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
            }
            foreach (var chunk in streaming.LandingChunks)
            {
                streaming.PendingUnloads.Remove(chunk);
                streaming.CachedZChunks.Remove(chunk);
                streaming.CachedAdjacentPrefetchChunks.Remove(chunk);
                if (streaming.PartialUnloads.TryGetValue(chunk, out var partial))
                    partial.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
            }
            foreach (var chunk in streaming.AdjacentPrefetchChunks)
            {
                streaming.PendingUnloads.Remove(chunk);
                streaming.CachedZChunks.Remove(chunk);
                streaming.CachedAdjacentPrefetchChunks.Remove(chunk);
                if (streaming.PartialUnloads.TryGetValue(chunk, out var partial))
                    partial.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
            }
            CacheMoonlightDepartedAdjacentPrefetchChunks(biome, active, streaming);
            foreach (var (chunk, partial) in streaming.PartialUnloads)
            {
                if (partial.Phase == MoonlightBiomePartialUnloadPhase.Restoring &&
                    !IsMoonlightChunkRetained(active, streaming, chunk) &&
                    !MoonlightZCacheAlive(streaming, chunk))
                {
                    partial.Phase = MoonlightBiomePartialUnloadPhase.Entities;
                }
            }

            streaming.PreviousActiveChunks.Clear();
            streaming.PreviousActiveChunks.UnionWith(active);
            streaming.PreviousActiveChunks.UnionWith(streaming.LandingChunks);
            streaming.PreviousActiveChunks.UnionWith(streaming.AdjacentPrefetchChunks);
            streaming.PreviousAdjacentPrefetchChunks.Clear();
            streaming.PreviousAdjacentPrefetchChunks.UnionWith(streaming.AdjacentPrefetchChunks);
        }

        var unloadPressure = MoonlightBiomeHasUnloadPressure(streaming);

        var configuredOperations = Math.Clamp(
            streaming.BackgroundChunksPerTick,
            0,
            MaxMoonlightBackgroundChunksPerTick);
        var operations = unloadPressure
            ? Math.Max(MaxMoonlightForcedUnloadOperationsPerTick, configuredOperations)
            : Math.Max(1, configuredOperations);
        var completedChunks = 0;
        var completionLimit = Math.Max(1, configuredOperations);
        var forcedSelectionUsed = false;
        var selectedChunk = default(Vector2i);
        MoonlightBiomePartialUnloadState? selectedState = null;

        for (var operation = 0; operation < operations; operation++)
        {
            if (unloadPressure && completedChunks >= completionLimit)
                break;

            var budgetExpired = MoonlightStreamingBudgetExpired();
            var forcedLimit = unloadPressure ? MaxMoonlightForcedUnloadOperationsPerTick : 1;
            if (budgetExpired && _moonlightForcedUnloadOperations >= forcedLimit)
                break;

            if (selectedState == null)
            {
                if (budgetExpired)
                {
                    if (forcedSelectionUsed)
                        break;
                    forcedSelectionUsed = true;
                }

                if (!TryGetMoonlightPartialUnload(streaming, out selectedChunk, out selectedState) &&
                    !TryStartMoonlightUnload(
                        biome,
                        active,
                        streaming,
                        unloadPressure,
                        out selectedChunk,
                        out selectedState))
                {
                    break;
                }
            }

            if (budgetExpired)
                _moonlightForcedUnloadOperations++;

            var chunk = selectedChunk;
            var currentState = selectedState!;
            switch (currentState.Phase)
            {
                case MoonlightBiomePartialUnloadPhase.Entities:
                    if (_moonlightUnloadEntitiesProcessed >= unloadEntityLimit)
                    {
                        TrimMoonlightUnloadDictionaries(streaming);
                        return;
                    }

                    using (_moonlightProfiler.Value("MoonlightBiome.UnloadEntitySlice"))
                    {
                        var remaining = unloadEntityLimit - _moonlightUnloadEntitiesProcessed;
                        _moonlightUnloadEntitiesProcessed += UnloadMoonlightEntitySlice(
                            biome,
                            gridUid,
                            grid,
                            chunk,
                            streaming,
                            currentState,
                            Math.Min(
                                remaining,
                                Math.Clamp(streaming.UnloadEntitiesPerSlice, 1, MoonlightChunkCells)),
                            stopWhenBudgetExpires: !budgetExpired);
                    }
                    break;
                case MoonlightBiomePartialUnloadPhase.Finalize:
                    if (IsMoonlightChunkRetained(active, streaming, chunk))
                    {
                        currentState.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
                        goto case MoonlightBiomePartialUnloadPhase.Restoring;
                    }

                    using (_moonlightProfiler.Value("MoonlightBiome.UnloadFinalize"))
                    {
                        AdvanceMoonlightUnloadFinalize(
                            biome,
                            gridUid,
                            grid,
                            chunk,
                            seed,
                            currentState,
                            Math.Clamp(streaming.UnloadCellsPerSlice, 1, MoonlightChunkCells),
                            stopWhenBudgetExpires: !budgetExpired);
                    }
                    break;
                case MoonlightBiomePartialUnloadPhase.Commit:
                    if (IsMoonlightChunkRetained(active, streaming, chunk))
                    {
                        currentState.Phase = MoonlightBiomePartialUnloadPhase.Restoring;
                        goto case MoonlightBiomePartialUnloadPhase.Restoring;
                    }

                    using (_moonlightProfiler.Value("MoonlightBiome.UnloadCommit"))
                    {
                        CommitMoonlightUnload(biome, gridUid, grid, chunk, streaming, currentState);
                    }
                    completedChunks++;
                    break;
                case MoonlightBiomePartialUnloadPhase.Restoring:
                    if (_moonlightUnloadEntitiesProcessed >= unloadEntityLimit)
                    {
                        TrimMoonlightUnloadDictionaries(streaming);
                        return;
                    }

                    using (_moonlightProfiler.Value("MoonlightBiome.UnloadRestore"))
                    {
                        var remaining = unloadEntityLimit - _moonlightUnloadEntitiesProcessed;
                        _moonlightUnloadEntitiesProcessed += RestoreMoonlightUnload(
                            biome,
                            gridUid,
                            grid,
                            chunk,
                            seed,
                            streaming,
                            currentState,
                            Math.Min(
                                remaining,
                                Math.Clamp(streaming.UnloadEntitiesPerSlice, 1, MoonlightChunkCells)),
                            stopWhenBudgetExpires: !budgetExpired);
                    }
                    break;
            }

            if (!streaming.PartialUnloads.TryGetValue(chunk, out var continuingState) ||
                !ReferenceEquals(currentState, continuingState))
            {
                selectedState = null;
            }

            if (MoonlightStreamingBudgetExpired() &&
                _moonlightForcedUnloadOperations >= forcedLimit)
            {
                break;
            }
        }

        TrimMoonlightUnloadDictionaries(streaming);
    }

    private static void TrimMoonlightUnloadDictionaries(MoonlightBiomeStreamingComponent streaming)
    {
        if (streaming.PendingUnloads.Count <= 256)
            TrimMoonlightDictionary(streaming.PendingUnloads, 16);
        if (streaming.PartialUnloads.Count <= 64)
            TrimMoonlightDictionary(streaming.PartialUnloads, 8);
    }

    private bool TryStartMoonlightUnload(
        BiomeComponent biome,
        HashSet<Vector2i> active,
        MoonlightBiomeStreamingComponent streaming,
        bool ignoreDelay,
        out Vector2i chunk,
        [NotNullWhen(true)] out MoonlightBiomePartialUnloadState? state)
    {
        chunk = default;
        state = null;
        var found = false;
        var foundPartial = false;
        var foundDeadline = TimeSpan.MaxValue;
        var pressureCandidates = 0;

        _moonlightStaleUnloadChunks.Clear();
        foreach (var (candidate, deadline) in streaming.PendingUnloads)
        {
            if (_moonlightRearmedUnloadChunks.Contains(candidate))
                continue;

            if (IsMoonlightChunkRetained(active, streaming, candidate))
            {
                _moonlightStaleUnloadChunks.Add(candidate);
                continue;
            }

            var partial = streaming.PartialLoads.ContainsKey(candidate);
            if (!partial && !biome.LoadedChunks.Contains(candidate))
            {
                _moonlightStaleUnloadChunks.Add(candidate);
                continue;
            }

            if (MoonlightZCacheAlive(streaming, candidate) ||
                !ignoreDelay && _moonlightTiming.CurTime < deadline)
            {
                continue;
            }

            if (ignoreDelay && pressureCandidates++ >= MaxMoonlightPressureUnloadScan)
                break;

            if (found && (foundPartial && !partial ||
                foundPartial == partial &&
                (deadline > foundDeadline ||
                 deadline == foundDeadline && CompareMoonlightChunks(candidate, chunk) >= 0)))
            {
                continue;
            }

            chunk = candidate;
            found = true;
            foundPartial = partial;
            foundDeadline = deadline;
        }

        foreach (var stale in _moonlightStaleUnloadChunks)
            streaming.PendingUnloads.Remove(stale);

        if (!found)
            return false;

        var partialCursor = 0;
        var priorityCells = 0UL;
        var materializedCells = ulong.MaxValue;
        if (foundPartial)
        {
            if (!streaming.PartialLoads.Remove(chunk, out partialCursor))
                return false;
            streaming.PriorityLoadedCells.Remove(chunk, out priorityCells);
            streaming.MaterializedCells.Remove(chunk, out materializedCells);
            materializedCells |= MoonlightCellMask(0, partialCursor) | priorityCells;
        }
        else if (!biome.LoadedChunks.Remove(chunk))
        {
            return false;
        }
        else
        {
            InvalidateMoonlightOpeningScansForChunk(streaming, chunk);
        }

        streaming.PendingUnloads.Remove(chunk);
        state = new MoonlightBiomePartialUnloadState
        {
            WasPartial = foundPartial,
            PartialCursor = Math.Clamp(partialCursor, 0, MoonlightChunkCells),
            PriorityCells = priorityCells,
            MaterializedCells = materializedCells,
        };
        streaming.PartialUnloads.Add(chunk, state);
        return true;
    }

    private static bool TryGetMoonlightPartialUnload(
        MoonlightBiomeStreamingComponent streaming,
        out Vector2i chunk,
        [NotNullWhen(true)] out MoonlightBiomePartialUnloadState? state)
    {
        chunk = default;
        state = null;
        var found = false;
        var foundRank = int.MaxValue;

        foreach (var (candidate, candidateState) in streaming.PartialUnloads)
        {
            var rank = candidateState.Phase == MoonlightBiomePartialUnloadPhase.Restoring
                ? 0
                : candidateState.WasPartial
                    ? 1
                    : 2;
            if (found && (rank > foundRank ||
                rank == foundRank && CompareMoonlightChunks(candidate, chunk) >= 0))
            {
                continue;
            }

            chunk = candidate;
            state = candidateState;
            found = true;
            foundRank = rank;
        }

        return found;
    }

    private int UnloadMoonlightEntitySlice(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        MoonlightBiomeStreamingComponent streaming,
        MoonlightBiomePartialUnloadState state,
        int limit,
        bool stopWhenBudgetExpires = true)
    {
        if (!biome.LoadedEntities.TryGetValue(chunk, out var loaded) || loaded.Count == 0)
        {
            biome.LoadedEntities.Remove(chunk);
            state.Phase = MoonlightBiomePartialUnloadPhase.Finalize;
            return 0;
        }

        biome.ModifiedTiles.TryGetValue(chunk, out var modified);
        modified ??= _tilePool.Get();
        var depth = MoonlightBiomeDepth(gridUid);
        var processed = 0;
        while (loaded.Count > 0 && processed < limit)
        {
            var tile = default(Vector2i);
            foreach (var pair in loaded)
            {
                tile = pair.Value;
                break;
            }

            _moonlightUnloadEntities.Clear();
            foreach (var pair in loaded)
            {
                if (pair.Value == tile)
                    _moonlightUnloadEntities.Add((pair.Key, pair.Value));
            }

            MoonlightBiomeMarkerCellState? marker = null;
            if (streaming.MarkerCells.TryGetValue(chunk, out var markerCells))
                markerCells.TryGetValue(tile, out marker);

            var canUnload = true;
            foreach (var (entity, _) in _moonlightUnloadEntities)
            {
                if (marker != null && !marker.Entities.Contains(entity) ||
                    Deleted(entity) || !_xformQuery.TryGetComponent(entity, out var xform) ||
                    xform.ParentUid != gridUid ||
                    (marker == null || marker.Root != entity || marker.BaselineComponents == null) &&
                    _mapSystem.LocalToTile(gridUid, grid, xform.Coordinates) != tile ||
                    MoonlightHasPersistentBiomeDependent(gridUid, grid, tile, entity) ||
                    !(marker == null
                        ? MoonlightCanUnloadTrackedBiomeEntity(biome, gridUid, grid, tile, entity, depth)
                        : MoonlightCanUnloadMarkerEntity(marker, gridUid, entity, depth)))
                {
                    canUnload = false;
                    break;
                }
            }
            if (marker != null && marker.Entities.Count != _moonlightUnloadEntities.Count)
                canUnload = false;

            if (canUnload)
            {
                foreach (var (entity, _) in _moonlightUnloadEntities)
                    Del(entity);
                marker?.Entities.Clear();
                state.RemovedEntityCells.Add(tile);
            }
            else
            {
                modified.Add(tile);
            }

            if (marker != null && (!canUnload || modified.Contains(tile)))
                marker.Modified = true;

            foreach (var (entity, _) in _moonlightUnloadEntities)
                loaded.Remove(entity);
            processed += _moonlightUnloadEntities.Count;

            if (stopWhenBudgetExpires && MoonlightStreamingBudgetExpired())
                break;
        }

        if (loaded.Count == 0)
        {
            biome.LoadedEntities.Remove(chunk);
            state.Phase = MoonlightBiomePartialUnloadPhase.Finalize;
        }

        StoreMoonlightModifiedTiles(biome, chunk, modified);
        return processed;
    }

    private void AdvanceMoonlightUnloadFinalize(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        int seed,
        MoonlightBiomePartialUnloadState state,
        int limit,
        bool stopWhenBudgetExpires = true)
    {
        biome.ModifiedTiles.TryGetValue(chunk, out var modified);
        modified ??= _tilePool.Get();

        var processed = 0;
        state.FinalizeCursor = Math.Clamp(state.FinalizeCursor, 0, MoonlightChunkCells);
        while (state.FinalizeCursor < MoonlightChunkCells && processed < Math.Clamp(limit, 1, MoonlightChunkCells))
        {
            if (processed > 0 && stopWhenBudgetExpires && MoonlightStreamingBudgetExpired())
                break;

            var remaining = state.MaterializedCells & (ulong.MaxValue << state.FinalizeCursor);
            if (remaining == 0)
            {
                state.FinalizeCursor = MoonlightChunkCells;
                break;
            }

            var cell = BitOperations.TrailingZeroCount(remaining);
            state.FinalizeCursor = cell + 1;
            processed++;

            var x = cell / ChunkSize;
            var y = cell % ChunkSize;
            var indices = new Vector2i(x + chunk.X, y + chunk.Y);
            if (modified.Contains(indices))
                continue;

            if (MoonlightHasBlockingAnchoredEntity(gridUid, grid, indices))
            {
                modified.Add(indices);
                continue;
            }

            var hasTile = _mapSystem.TryGetTileRef(gridUid, grid, indices, out var tileRef);
            if (!TryGetTile(indices, biome.Layers, seed, (Entity<MapGridComponent>?) null, out var biomeTile) ||
                hasTile && tileRef.Tile != biomeTile.Value)
            {
                modified.Add(indices);
                continue;
            }

            if (hasTile && !tileRef.Tile.IsEmpty)
                state.ClearableCells |= 1UL << cell;

            if (stopWhenBudgetExpires && MoonlightStreamingBudgetExpired())
                break;
        }

        if (state.FinalizeCursor < MoonlightChunkCells &&
            (state.MaterializedCells & (ulong.MaxValue << state.FinalizeCursor)) == 0)
            state.FinalizeCursor = MoonlightChunkCells;

        StoreMoonlightModifiedTiles(biome, chunk, modified);
        if (state.FinalizeCursor >= MoonlightChunkCells)
            state.Phase = MoonlightBiomePartialUnloadPhase.Commit;
    }

    private void CommitMoonlightUnload(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        MoonlightBiomeStreamingComponent streaming,
        MoonlightBiomePartialUnloadState state)
    {
        biome.ModifiedTiles.TryGetValue(chunk, out var modified);
        modified ??= _tilePool.Get();

        if (biome.LoadedDecals.Remove(chunk, out var decals))
        {
            foreach (var (decal, indices) in decals)
            {
                if (!_decals.RemoveDecal(gridUid, decal))
                    modified.Add(indices);
            }
        }

        _unloadTiles.Clear();
        for (var cell = 0; cell < MoonlightChunkCells; cell++)
        {
            if ((state.ClearableCells & (1UL << cell)) == 0)
                continue;

            var x = cell / ChunkSize;
            var y = cell % ChunkSize;
            var indices = new Vector2i(x + chunk.X, y + chunk.Y);
            if (modified.Contains(indices))
                continue;

            if (MoonlightHasBlockingAnchoredEntity(gridUid, grid, indices))
            {
                modified.Add(indices);
                continue;
            }

            _unloadTiles.Add((indices, Tile.Empty));
        }

        SetMoonlightBiomeTiles(gridUid, grid, _unloadTiles);
        _unloadTiles.Clear();

        if (streaming.MarkerCells.TryGetValue(chunk, out var markerCells))
        {
            foreach (var (tile, marker) in markerCells)
            {
                if (!Deleted(marker.Root))
                    RemComp<MoonlightBiomeAmbientMarkerComponent>(marker.Root);

                if (marker.Modified || modified.Contains(tile))
                    continue;

                var nodes = biome.PendingMarkers.GetOrNew(chunk).GetOrNew(marker.Layer);
                if (!nodes.Contains(tile))
                    nodes.Add(tile);
            }

            streaming.MarkerCells.Remove(chunk);
        }

        streaming.PartialUnloads.Remove(chunk);
        streaming.PendingUnloads.Remove(chunk);
        StoreMoonlightModifiedTiles(biome, chunk, modified);
    }

    private int RestoreMoonlightUnload(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        int seed,
        MoonlightBiomeStreamingComponent streaming,
        MoonlightBiomePartialUnloadState state,
        int limit,
        Vector2i? priorityCell = null,
        bool stopWhenBudgetExpires = true)
    {
        biome.ModifiedTiles.TryGetValue(chunk, out var modified);
        modified ??= _tilePool.Get();
        _moonlightRestoreCells.Clear();
        if (priorityCell is { } requested)
        {
            if (state.RemovedEntityCells.Contains(requested))
                _moonlightRestoreCells.Add(requested);
        }
        else
        {
            foreach (var tile in state.RemovedEntityCells)
                _moonlightRestoreCells.Add(tile);
            _moonlightRestoreCells.Sort(CompareMoonlightChunks);
            if (_moonlightRestoreCells.Count > limit)
                _moonlightRestoreCells.RemoveRange(limit, _moonlightRestoreCells.Count - limit);
        }

        biome.LoadedEntities.TryGetValue(chunk, out var loaded);
        var processed = 0;
        foreach (var tile in _moonlightRestoreCells)
        {
            MoonlightBiomeMarkerCellState? marker = null;
            if (streaming.MarkerCells.TryGetValue(chunk, out var markerCells))
                markerCells.TryGetValue(tile, out marker);

            if (!modified.Contains(tile))
            {
                _moonlightUnloadEntities.Clear();
                if (loaded != null)
                {
                    foreach (var pair in loaded)
                    {
                        if (pair.Value == tile)
                            _moonlightUnloadEntities.Add((pair.Key, pair.Value));
                    }
                }

                var canRestore = true;
                var depth = MoonlightBiomeDepth(gridUid);
                foreach (var (entity, _) in _moonlightUnloadEntities)
                {
                    if (marker != null && !marker.Entities.Contains(entity) ||
                        Deleted(entity) || !_xformQuery.TryGetComponent(entity, out var xform) ||
                        xform.ParentUid != gridUid ||
                        (marker == null || marker.Root != entity || marker.BaselineComponents == null) &&
                        _mapSystem.LocalToTile(gridUid, grid, xform.Coordinates) != tile ||
                        MoonlightHasPersistentBiomeDependent(gridUid, grid, tile, entity) ||
                        !(marker == null
                            ? MoonlightCanUnloadTrackedBiomeEntity(biome, gridUid, grid, tile, entity, depth)
                            : MoonlightCanUnloadMarkerEntity(marker, gridUid, entity, depth)))
                    {
                        canRestore = false;
                        break;
                    }
                }

                if (canRestore)
                {
                    foreach (var (entity, _) in _moonlightUnloadEntities)
                    {
                        Del(entity);
                        loaded!.Remove(entity);
                    }

                    if (MoonlightHasBlockingAnchoredEntity(gridUid, grid, tile))
                    {
                        modified.Add(tile);
                        if (marker != null)
                            marker.Modified = true;
                    }
                    else if (marker is { Modified: false })
                    {
                        loaded = SpawnMoonlightBiomeMarkerEntity(
                            marker.Prototype,
                            gridUid,
                            grid,
                            tile,
                            loaded,
                            marker);
                    }
                    else if (marker == null && TryGetEntity(tile, biome, (gridUid, grid), out var prototype))
                    {
                        loaded = SpawnMoonlightBiomeEntity(prototype, gridUid, grid, tile, loaded);
                    }
                }
                else
                {
                    modified.Add(tile);
                    if (marker != null)
                        marker.Modified = true;
                }
            }
            else if (marker != null)
            {
                marker.Modified = true;
            }

            state.RemovedEntityCells.Remove(tile);
            processed++;

            if (stopWhenBudgetExpires && MoonlightStreamingBudgetExpired())
                break;
        }

        if (loaded is { Count: > 0 })
            biome.LoadedEntities[chunk] = loaded;
        else
            biome.LoadedEntities.Remove(chunk);

        StoreMoonlightModifiedTiles(biome, chunk, modified);
        if (state.RemovedEntityCells.Count > 0)
            return processed;

        streaming.PartialUnloads.Remove(chunk);
        streaming.PartialLoads.Remove(chunk);
        streaming.PriorityLoadedCells.Remove(chunk);
        streaming.MaterializedCells.Remove(chunk);
        if (_activeChunks.TryGetValue(biome, out var active) &&
            IsMoonlightChunkRetained(active, streaming, chunk))
        {
            streaming.PendingUnloads.Remove(chunk);
        }
        else
        {
            streaming.PendingUnloads.TryAdd(chunk, GetMoonlightUnloadDeadline(streaming, chunk));
            _moonlightRearmedUnloadChunks.Add(chunk);
        }

        if (!state.WasPartial || state.PartialCursor >= MoonlightChunkCells)
        {
            if (biome.LoadedChunks.Add(chunk))
                InvalidateMoonlightOpeningScansForChunk(streaming, chunk);
            return processed;
        }

        var cursor = Math.Clamp(state.PartialCursor, 0, MoonlightChunkCells);
        streaming.PartialLoads[chunk] = cursor;
        var sequential = cursor == 0 ? 0UL : (1UL << cursor) - 1UL;
        var priority = state.PriorityCells & ~sequential;
        if (priority != 0)
            streaming.PriorityLoadedCells[chunk] = priority;

        var materialized = state.MaterializedCells & ~sequential;
        if (materialized != 0 || cursor != 0)
            streaming.MaterializedCells[chunk] = materialized | sequential;
        return processed;
    }

    private void StoreMoonlightModifiedTiles(BiomeComponent biome, Vector2i chunk, HashSet<Vector2i> modified)
    {
        if (modified.Count > 0)
        {
            biome.ModifiedTiles[chunk] = modified;
            return;
        }

        biome.ModifiedTiles.Remove(chunk);
        _tilePool.Return(modified);
    }

    private bool MoonlightBiomeHasUnloadPressure(MoonlightBiomeStreamingComponent streaming)
    {
        var limit = Math.Clamp(streaming.MaxUnloadBacklogBeforeThrottling, 0, 4096);
        var backlog = streaming.PartialUnloads.Count + streaming.PendingUnloads.Count;

        foreach (var chunk in streaming.CachedZChunks.Keys)
        {
            if (!MoonlightZCacheAlive(streaming, chunk))
                continue;
            if (streaming.PartialUnloads.ContainsKey(chunk))
                backlog--;
            if (streaming.PendingUnloads.ContainsKey(chunk))
                backlog--;
        }

        return backlog > limit;
    }

    private bool MoonlightBiomeHasReadyUnload(MoonlightBiomeStreamingComponent streaming)
    {
        if (streaming.PendingUnloads.Count == 0)
            return false;
        if (MoonlightBiomeHasUnloadPressure(streaming))
            return true;

        foreach (var (chunk, deadline) in streaming.PendingUnloads)
        {
            if (!MoonlightZCacheAlive(streaming, chunk) && deadline <= _moonlightTiming.CurTime)
                return true;
        }

        return false;
    }

    private static bool MoonlightBiomeHasInactivePreviousChunks(
        BiomeComponent biome,
        HashSet<Vector2i> active,
        MoonlightBiomeStreamingComponent streaming)
    {
        foreach (var chunk in streaming.PreviousActiveChunks)
        {
            if (!IsMoonlightChunkRetained(active, streaming, chunk) &&
                (biome.LoadedChunks.Contains(chunk) || streaming.PartialLoads.ContainsKey(chunk)))
            {
                return true;
            }
        }

        return false;
    }
}
