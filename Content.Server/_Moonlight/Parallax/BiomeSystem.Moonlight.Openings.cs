using System.Numerics;
using Content.Server._Moonlight.Station;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly MoonlightZLevelOpeningCache _moonlightOpeningCache = new();
    private readonly List<Entity<MapGridComponent>> _moonlightOpeningGrids = new();
    private readonly List<(Vector2 Center, float Distance)> _moonlightSoundOpenings = new();
    private readonly List<Box2> _moonlightOpeningBounds = new();
    private readonly List<MoonlightBiomeOpeningScanKey> _moonlightStaleOpeningScans = new();
    private const int MaxMoonlightOpeningSnapshotChunks = MoonlightChunkCells * 4;

    internal bool TryFindMoonlightZLevelOpening(
        EntityUid map,
        MapId mapId,
        Vector2 position,
        float radius,
        out Vector2 opening)
    {
        opening = position;
        if (!MoonlightIsTileOpaque(map, position))
            return true;

        if (!_moonlightOpeningCache.TryFindNearestOpeningCenterNear(
                mapId, position, radius, out opening, _moonlightOpeningGrids,
                _mapSystem, _transform, TileDefManager, edgeOnly: false))
        {
            return false;
        }

        if (!MoonlightIsTileOpaque(map, opening))
            return true;

        // A second grid or procedural terrain can cover an opening in the cached grid.
        _moonlightSoundOpenings.Clear();
        _moonlightOpeningCache.FindOpeningCentersNear(mapId, position, radius, _moonlightSoundOpenings,
            _moonlightOpeningGrids, _mapSystem, _transform, TileDefManager, edgeOnly: false);

        var nearest = float.PositiveInfinity;
        foreach (var (center, distance) in _moonlightSoundOpenings)
        {
            if (distance >= nearest || MoonlightIsTileOpaque(map, center))
                continue;

            nearest = distance;
            opening = center;
        }

        return float.IsFinite(nearest);
    }

    private void PruneMoonlightOpeningScans(MoonlightBiomeStreamingComponent streaming)
    {
        _moonlightStaleOpeningScans.Clear();
        foreach (var (key, scan) in streaming.OpeningScans)
        {
            if (scan.LastRequestGeneration != streaming.OpeningScanGeneration &&
                _moonlightTiming.CurTime - scan.LastRequestTime >= streaming.OpeningCacheDuration)
            {
                _moonlightStaleOpeningScans.Add(key);
            }
        }

        foreach (var key in _moonlightStaleOpeningScans)
            streaming.OpeningScans.Remove(key);

        var maxEntries = Math.Clamp(streaming.MaxOpeningCacheEntries, 1, 128);
        var excess = streaming.OpeningScans.Count - maxEntries;
        if (excess > 0)
        {
            _moonlightStaleOpeningScans.Clear();
            _moonlightStaleOpeningScans.AddRange(streaming.OpeningScans.Keys);
            _moonlightStaleOpeningScans.Sort((left, right) =>
            {
                var leftScan = streaming.OpeningScans[left];
                var rightScan = streaming.OpeningScans[right];
                var leftCurrent = leftScan.LastRequestGeneration == streaming.OpeningScanGeneration;
                var rightCurrent = rightScan.LastRequestGeneration == streaming.OpeningScanGeneration;
                var comparison = leftCurrent.CompareTo(rightCurrent);
                if (comparison != 0)
                    return comparison;

                var leftComplete = leftScan.Phase == MoonlightBiomeOpeningScanPhase.Complete;
                var rightComplete = rightScan.Phase == MoonlightBiomeOpeningScanPhase.Complete;
                comparison = rightComplete.CompareTo(leftComplete);
                if (comparison != 0)
                    return comparison;

                comparison = leftScan.Phase.CompareTo(rightScan.Phase);
                if (comparison != 0)
                    return comparison;

                comparison = leftScan.OpeningChunkMasks.Count.CompareTo(rightScan.OpeningChunkMasks.Count);
                if (comparison != 0)
                    return comparison;

                comparison = leftScan.LastRequestTime.CompareTo(rightScan.LastRequestTime);
                return comparison != 0 ? comparison : CompareMoonlightOpeningScanKeys(left, right);
            });

            for (var i = 0; i < excess; i++)
                streaming.OpeningScans.Remove(_moonlightStaleOpeningScans[i]);
        }

        TrimMoonlightDictionary(streaming.OpeningScans, maxEntries);
    }

    private bool TryAdmitMoonlightOpeningScan(
        MoonlightBiomeStreamingComponent streaming,
        MoonlightBiomeOpeningScanKey key,
        MoonlightBiomeOpeningScanState scan)
    {
        var maxEntries = Math.Clamp(streaming.MaxOpeningCacheEntries, 1, 128);
        while (streaming.OpeningScans.Count >= maxEntries)
        {
            if (!TryGetMoonlightOpeningAdmissionCandidate(streaming, out var candidate))
                return false;

            streaming.OpeningScans.Remove(candidate);
        }

        streaming.OpeningScans.Add(key, scan);
        return true;
    }

    private static bool TryGetMoonlightOpeningAdmissionCandidate(
        MoonlightBiomeStreamingComponent streaming,
        out MoonlightBiomeOpeningScanKey candidate)
    {
        candidate = default;
        var found = false;
        var foundRank = int.MaxValue;
        var previousGeneration = unchecked(streaming.OpeningScanGeneration - 1);
        if (previousGeneration == 0)
            previousGeneration--;

        foreach (var (key, scan) in streaming.OpeningScans)
        {
            var stale = scan.LastRequestGeneration != streaming.OpeningScanGeneration &&
                        scan.LastRequestGeneration != previousGeneration;
            var served = scan.LastRequestGeneration == streaming.OpeningScanGeneration &&
                         scan.Phase == MoonlightBiomeOpeningScanPhase.Complete;
            if (!stale && !served)
                continue;

            var rank = stale ? 0 : 1;
            if (found &&
                (rank > foundRank ||
                 rank == foundRank && CompareMoonlightOpeningScanKeys(key, candidate) >= 0))
            {
                continue;
            }

            found = true;
            foundRank = rank;
            candidate = key;
        }

        return found;
    }

    private static int CompareMoonlightOpeningScanKeys(
        MoonlightBiomeOpeningScanKey left,
        MoonlightBiomeOpeningScanKey right)
    {
        var comparison = CompareMoonlightChunks(left.RequiredFirstChunk, right.RequiredFirstChunk);
        if (comparison != 0)
            return comparison;

        comparison = CompareMoonlightChunks(left.RequiredLastChunk, right.RequiredLastChunk);
        if (comparison != 0)
            return comparison;

        comparison = CompareMoonlightChunks(left.FirstTile, right.FirstTile);
        return comparison != 0 ? comparison : CompareMoonlightChunks(left.LastTile, right.LastTile);
    }

    private void InvalidateMoonlightOpeningScansForChunk(
        MoonlightBiomeStreamingComponent streaming,
        Vector2i chunk)
    {
        if (streaming.OpeningScans.Count == 0)
            return;

        var chunkLast = chunk + new Vector2i(ChunkSize - 1, ChunkSize - 1);
        _moonlightStaleOpeningScans.Clear();
        foreach (var (key, scan) in streaming.OpeningScans)
        {
            if (chunk.X <= scan.LastTile.X &&
                chunkLast.X >= scan.FirstTile.X &&
                chunk.Y <= scan.LastTile.Y &&
                chunkLast.Y >= scan.FirstTile.Y)
            {
                _moonlightStaleOpeningScans.Add(key);
            }
        }

        foreach (var key in _moonlightStaleOpeningScans)
            streaming.OpeningScans.Remove(key);
    }

    private void OnMoonlightOpeningGridRemoved(GridRemovalEvent args)
    {
        _moonlightOpeningCache.RemoveGrid(args.EntityUid);
    }

    private bool TryGetMoonlightOpeningWorldBounds(
        EntityUid gridUid,
        BiomeComponent biome,
        MapGridComponent grid,
        Box2 localBounds,
        out Box2 openingWorldBounds)
    {
        return TryGetMoonlightOpeningWorldBoundsState(
            gridUid,
            biome,
            grid,
            localBounds,
            out openingWorldBounds,
            out _);
    }

    private bool TryGetMoonlightOpeningWorldBoundsState(
        EntityUid gridUid,
        BiomeComponent biome,
        MapGridComponent grid,
        Box2 localBounds,
        out Box2 openingWorldBounds,
        out bool pending)
    {
        if (!_moonlightStreamingQuery.TryComp(gridUid, out var streaming))
        {
            pending = false;
            return TryGetMoonlightOpeningWorldBoundsAtomic(gridUid, biome, grid, localBounds, out openingWorldBounds);
        }

        IncludeMoonlightStreamingBudget(streaming);
        pending = false;

        var requiredFirstChunk = (localBounds.BottomLeft / ChunkSize).Floored();
        var requiredLastChunk = (localBounds.TopRight / ChunkSize).Floored();
        var exactFirstTile = new Vector2i(
            (int) MathF.Floor(localBounds.Left) - 1,
            (int) MathF.Floor(localBounds.Bottom) - 1);
        var exactLastTile = new Vector2i(
            (int) MathF.Floor(localBounds.Right) + 1,
            (int) MathF.Floor(localBounds.Top) + 1);
        var openingChunkSize = _moonlightOpeningCache.ChunkSize;
        var firstOpeningChunk = SharedMapSystem.GetChunkIndices(exactFirstTile, openingChunkSize);
        var lastOpeningChunk = SharedMapSystem.GetChunkIndices(exactLastTile, openingChunkSize);
        var openingChunkWidth = (long) lastOpeningChunk.X - firstOpeningChunk.X + 1L;
        var openingChunkHeight = (long) lastOpeningChunk.Y - firstOpeningChunk.Y + 1L;
        if (openingChunkWidth <= 0L ||
            openingChunkHeight <= 0L ||
            openingChunkWidth > MaxMoonlightOpeningSnapshotChunks ||
            openingChunkHeight > MaxMoonlightOpeningSnapshotChunks ||
            openingChunkWidth * openingChunkHeight > MaxMoonlightOpeningSnapshotChunks)
        {
            openingWorldBounds = default;
            return false;
        }

        var firstTile = firstOpeningChunk * openingChunkSize;
        var lastTile = (lastOpeningChunk + Vector2i.One) * openingChunkSize - Vector2i.One;
        var key = new MoonlightBiomeOpeningScanKey(
            requiredFirstChunk,
            requiredLastChunk,
            firstTile,
            lastTile);
        var revision = _moonlightOpeningCache.GetRevision((gridUid, grid));

        MoonlightBiomeOpeningScanState? scan = null;
        if (streaming.OpeningScans.TryGetValue(key, out var cachedScan))
        {
            if (cachedScan.Revision == revision)
                scan = cachedScan;
            else
                streaming.OpeningScans.Remove(key);
        }

        if (scan == null)
        {
            if (!biome.LoadedChunks.Contains(requiredFirstChunk * ChunkSize))
            {
                pending = true;
                openingWorldBounds = default;
                return false;
            }

            scan = new MoonlightBiomeOpeningScanState(
                requiredFirstChunk,
                requiredLastChunk,
                firstTile,
                lastTile,
                revision,
                streaming.OpeningScanGeneration,
                _moonlightTiming.CurTime);
            scan.NextOpeningChunk = firstOpeningChunk;
            if (!TryAdmitMoonlightOpeningScan(streaming, key, scan))
            {
                pending = true;
                openingWorldBounds = default;
                return false;
            }
        }

        scan.LastRequestGeneration = streaming.OpeningScanGeneration;
        scan.LastRequestTime = _moonlightTiming.CurTime;
        if (scan.Phase == MoonlightBiomeOpeningScanPhase.Complete)
            return TryGetMoonlightOpeningSnapshotBounds(
                gridUid,
                grid,
                scan,
                exactFirstTile,
                exactLastTile,
                openingChunkSize,
                out openingWorldBounds);

        pending = true;

        if (scan.Phase == MoonlightBiomeOpeningScanPhase.WaitingForChunks &&
            scan.NextChunk.X <= scan.RequiredLastChunk.X &&
            !biome.LoadedChunks.Contains(scan.NextChunk * ChunkSize))
        {
            openingWorldBounds = default;
            return false;
        }

        if (!TryBeginMoonlightOpeningOperation(out var forced))
        {
            openingWorldBounds = default;
            return false;
        }

        var maxCells = Math.Clamp(streaming.OpeningCellsPerSlice, 1, MoonlightChunkCells);
        var processed = 0;

        while (scan.Phase == MoonlightBiomeOpeningScanPhase.WaitingForChunks &&
               scan.NextChunk.X <= scan.RequiredLastChunk.X)
        {
            var chunkOrigin = scan.NextChunk * ChunkSize;
            if (!biome.LoadedChunks.Contains(chunkOrigin))
            {
                openingWorldBounds = default;
                return false;
            }

            var hasNext = AdvanceMoonlightOpeningCursor(
                ref scan.NextChunk,
                scan.RequiredFirstChunk,
                scan.RequiredLastChunk);
            processed++;
            if (!hasNext)
                scan.Phase = MoonlightBiomeOpeningScanPhase.Scanning;

            if (processed >= maxCells ||
                forced ||
                MoonlightStreamingBudgetExpired())
            {
                openingWorldBounds = default;
                return false;
            }
        }

        if (scan.Phase != MoonlightBiomeOpeningScanPhase.Scanning ||
            scan.NextOpeningChunk.X > lastOpeningChunk.X)
        {
            openingWorldBounds = default;
            return false;
        }

        while (scan.NextOpeningChunk.X <= lastOpeningChunk.X && processed < maxCells)
        {
            if (processed > 0 && (forced || MoonlightStreamingBudgetExpired()))
                break;

            var openingChunk = scan.NextOpeningChunk;
            var openingTile = openingChunk * openingChunkSize;
            var guardedChunk = SharedMapSystem.GetChunkIndices(openingTile, ChunkSize) * ChunkSize;
            var openingMask = 0UL;
            var cached = true;
            if (biome.LoadedChunks.Contains(guardedChunk))
            {
                cached = _moonlightOpeningCache.TryGetCachedChunkOpeningMask(
                    (gridUid, grid),
                    openingChunk,
                    out openingMask);
                if (!cached)
                {
                    if (processed > 0)
                        break;

                    if (!_moonlightOpeningCache.TryGetChunkOpeningMask(
                            (gridUid, grid),
                            openingChunk,
                            _mapSystem,
                            TileDefManager,
                            out openingMask))
                    {
                        streaming.OpeningScans.Remove(key);
                        openingWorldBounds = default;
                        return false;
                    }
                }
            }

            scan.OpeningChunkMasks[openingChunk] = openingMask;
            var hasNextOpeningChunk = AdvanceMoonlightOpeningCursor(
                ref scan.NextOpeningChunk,
                firstOpeningChunk,
                lastOpeningChunk);
            processed += cached ? 1 : maxCells;

            if (_moonlightOpeningCache.GetRevision((gridUid, grid)) != scan.Revision)
            {
                streaming.OpeningScans.Remove(key);
                openingWorldBounds = default;
                return false;
            }

            if (!hasNextOpeningChunk)
            {
                scan.Phase = MoonlightBiomeOpeningScanPhase.Complete;
                pending = false;
                return TryGetMoonlightOpeningSnapshotBounds(
                    gridUid,
                    grid,
                    scan,
                    exactFirstTile,
                    exactLastTile,
                    openingChunkSize,
                    out openingWorldBounds);
            }
        }

        openingWorldBounds = default;
        return false;
    }

    private bool TryGetMoonlightOpeningSnapshotBounds(
        EntityUid gridUid,
        MapGridComponent grid,
        MoonlightBiomeOpeningScanState scan,
        Vector2i exactFirstTile,
        Vector2i exactLastTile,
        int openingChunkSize,
        out Box2 openingWorldBounds)
    {
        var gridWorldMatrix = _transform.GetWorldMatrix(gridUid);
        var tileSize = grid.TileSize;
        var queryWorldBounds = gridWorldMatrix.TransformBox(new Box2(
            (Vector2) exactFirstTile * tileSize, (Vector2) (exactLastTile + Vector2i.One) * tileSize));
        var coveringGrids = _moonlightOpeningGrids;
        coveringGrids.Clear();
        _mapSystem.FindGridsIntersecting(Transform(gridUid).MapID, queryWorldBounds,
            ref coveringGrids, approx: true, includeMap: true);
        var checkCoverage = coveringGrids.Count > 1;

        if (!checkCoverage && scan.ExactQueryCached &&
            scan.ExactQueryFirstTile == exactFirstTile &&
            scan.ExactQueryLastTile == exactLastTile)
        {
            return TransformResult(out openingWorldBounds);
        }

        var firstOpeningChunk = SharedMapSystem.GetChunkIndices(exactFirstTile, openingChunkSize);
        var lastOpeningChunk = SharedMapSystem.GetChunkIndices(exactLastTile, openingChunkSize);
        var found = false;
        var firstOpeningTile = new Vector2i(int.MaxValue, int.MaxValue);
        var lastOpeningTile = new Vector2i(int.MinValue, int.MinValue);
        for (var x = firstOpeningChunk.X; x <= lastOpeningChunk.X; x++)
        for (var y = firstOpeningChunk.Y; y <= lastOpeningChunk.Y; y++)
        {
            var chunk = new Vector2i(x, y);
            if (!scan.OpeningChunkMasks.TryGetValue(chunk, out var openingMask) || openingMask == 0)
                continue;

            var chunkOrigin = chunk * openingChunkSize;
            var from = Vector2i.ComponentMax(exactFirstTile, chunkOrigin);
            var to = Vector2i.ComponentMin(
                exactLastTile,
                chunkOrigin + new Vector2i(openingChunkSize - 1, openingChunkSize - 1));
            var width = to.X - from.X + 1;
            var rowMask = ((1UL << width) - 1UL) << (from.X - chunkOrigin.X);
            var queryMask = 0UL;
            for (var tileY = from.Y; tileY <= to.Y; tileY++)
                queryMask |= rowMask << ((tileY - chunkOrigin.Y) * openingChunkSize);

            var matching = openingMask & queryMask;
            while (matching != 0)
            {
                var bit = BitOperations.TrailingZeroCount(matching);
                var tile = chunkOrigin + new Vector2i(bit % openingChunkSize, bit / openingChunkSize);
                matching &= matching - 1UL;
                if (checkCoverage && MoonlightZLevelOpeningCache.IsOpeningCovered(
                        (gridUid, grid), tile, gridWorldMatrix, coveringGrids,
                        _mapSystem, _transform, TileDefManager))
                {
                    continue;
                }

                firstOpeningTile = Vector2i.ComponentMin(firstOpeningTile, tile);
                lastOpeningTile = Vector2i.ComponentMax(lastOpeningTile, tile);
                found = true;
            }
        }

        // The raw snapshot remains reusable. Coverage is checked against live grids, so a moved
        // or damaged prefab floor cannot leave a stale filtered result in this query cache.
        scan.ExactQueryCached = !checkCoverage;
        scan.ExactQueryFirstTile = exactFirstTile;
        scan.ExactQueryLastTile = exactLastTile;
        scan.ExactQueryHasOpening = found;
        scan.ExactQueryFirstOpeningTile = firstOpeningTile;
        scan.ExactQueryLastOpeningTile = lastOpeningTile;
        return TransformResult(out openingWorldBounds);

        bool TransformResult(out Box2 result)
        {
            if (!scan.ExactQueryHasOpening)
            {
                result = default;
                return false;
            }

            var localMetres = new Box2(
                (Vector2) scan.ExactQueryFirstOpeningTile * tileSize,
                (Vector2) (scan.ExactQueryLastOpeningTile + Vector2i.One) * tileSize);
            result = gridWorldMatrix.TransformBox(localMetres);
            return true;
        }
    }

    private static bool AdvanceMoonlightOpeningCursor(
        ref Vector2i cursor,
        Vector2i first,
        Vector2i last)
    {
        if (cursor.Y < last.Y)
        {
            cursor = new Vector2i(cursor.X, cursor.Y + 1);
            return true;
        }

        cursor = new Vector2i(cursor.X + 1, first.Y);
        return cursor.X <= last.X;
    }

    private bool TryGetMoonlightOpeningWorldBoundsAtomic(
        EntityUid gridUid,
        BiomeComponent biome,
        MapGridComponent grid,
        Box2 localBounds,
        out Box2 openingWorldBounds)
    {
        var requiredChunks = new ChunkIndicesEnumerator(localBounds, ChunkSize);
        while (requiredChunks.MoveNext(out var chunkOrigin))
        {
            if (!biome.LoadedChunks.Contains(chunkOrigin.Value * ChunkSize))
            {
                openingWorldBounds = default;
                return false;
            }
        }

        var firstTile = new Vector2i(
            (int) MathF.Floor(localBounds.Left) - 1,
            (int) MathF.Floor(localBounds.Bottom) - 1);
        var lastTile = new Vector2i(
            (int) MathF.Floor(localBounds.Right) + 1,
            (int) MathF.Floor(localBounds.Top) + 1);
        var gridWorldMatrix = _transform.GetWorldMatrix(gridUid);
        var worldBounds = gridWorldMatrix.TransformBox(new Box2(
            (Vector2) firstTile * grid.TileSize, (Vector2) (lastTile + Vector2i.One) * grid.TileSize));
        var mapId = Transform(gridUid).MapID;
        var coveringGrids = _moonlightOpeningGrids;
        coveringGrids.Clear();
        _mapSystem.FindGridsIntersecting(mapId, worldBounds, ref coveringGrids,
            approx: true, includeMap: true);
        Func<Vector2i, bool>? includeOpening = coveringGrids.Count > 1
            ? tile => !MoonlightZLevelOpeningCache.IsOpeningCovered((gridUid, grid), tile,
                gridWorldMatrix, coveringGrids, _mapSystem, _transform, TileDefManager)
            : null;

        var firstChunk = SharedMapSystem.GetChunkIndices(firstTile, ChunkSize);
        var lastChunk = SharedMapSystem.GetChunkIndices(lastTile, ChunkSize);
        var found = false;
        var combinedLocalBounds = default(Box2);

        for (var chunkX = firstChunk.X; chunkX <= lastChunk.X; chunkX++)
        for (var chunkY = firstChunk.Y; chunkY <= lastChunk.Y; chunkY++)
        {
            var chunk = new Vector2i(chunkX, chunkY);
            var chunkOrigin = chunk * ChunkSize;
            if (!biome.LoadedChunks.Contains(chunkOrigin))
                continue;

            var chunkLast = chunkOrigin + new Vector2i(ChunkSize - 1, ChunkSize - 1);
            var searchStart = Vector2i.ComponentMax(firstTile, chunkOrigin);
            var searchEnd = Vector2i.ComponentMin(lastTile, chunkLast);
            if (!_moonlightOpeningCache.TryGetOpeningBounds(
                    (gridUid, grid),
                    searchStart,
                    searchEnd,
                    _mapSystem,
                    TileDefManager,
                    out var localOpeningBounds,
                    includeOpening))
            {
                continue;
            }

            combinedLocalBounds = found
                ? combinedLocalBounds.Union(localOpeningBounds)
                : localOpeningBounds;
            found = true;
        }

        if (!found)
        {
            openingWorldBounds = default;
            return false;
        }

        openingWorldBounds = _transform.GetWorldMatrix(gridUid).TransformBox(combinedLocalBounds);
        return true;
    }
}
