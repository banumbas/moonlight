using Content.Server.Ghost.Roles.Components;
using Content.Server._Moonlight.Station;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Markers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Profiling;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;
using System.Numerics;
using ChunkIndicesEnumerator = Robust.Shared.Map.Enumerators.ChunkIndicesEnumerator;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    private readonly List<string> _moonlightMarkerLayers = new();
    private readonly List<(string Layer, Vector2i Chunk)> _moonlightMarkerAreas = new();

    private void LoadMoonlightPendingMarkerNodes(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        int seed,
        MoonlightBiomeStreamingComponent streaming)
    {
        var entitySpawnLimit = GetMoonlightBackgroundEntitySpawnLimit(gridUid, streaming);
        var remainingSpawns = entitySpawnLimit - _moonlightBackgroundEntitySpawns;
        if (remainingSpawns <= 0)
            return;

        var active = _activeChunks[biome];
        var found = false;
        var foundRank = int.MaxValue;
        var chunk = default(Vector2i);
        foreach (var candidate in active)
        {
            var rank = streaming.AdjacentPrefetchChunks.Contains(candidate) ? 1 : 0;
            if (!biome.PendingMarkers.ContainsKey(candidate) || !biome.LoadedChunks.Contains(candidate) ||
                found && (rank > foundRank ||
                          rank == foundRank && CompareMoonlightChunks(candidate, chunk) >= 0))
            {
                continue;
            }

            chunk = candidate;
            found = true;
            foundRank = rank;
        }

        if (!found)
            return;

        if (!TryBeginMoonlightBoundedOperation(true))
            return;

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
    }

    private void AddMarkerChunksInRange(
        EntityUid gridUid,
        MapGridComponent grid,
        BiomeComponent biome,
        Vector2 worldPos,
        IBiomeMarkerLayer layer)
    {
        var loadArea = new Box2(0, 0, layer.Size, layer.Size);
        var halfLayer = new Vector2(layer.Size / 2f);
        var tileSize = MathF.Max(grid.TileSize, float.Epsilon);
        var localPos = Vector2.Transform(worldPos, _transform.GetInvWorldMatrix(gridUid)) / tileSize;

        var enumerator = new ChunkIndicesEnumerator(loadArea.Translated(localPos - halfLayer), layer.Size);

        while (enumerator.MoveNext(out var chunkOrigin))
        {
            var lay = _markerChunks[biome].GetOrNew(layer.ID);
            lay.Add(chunkOrigin.Value * layer.Size);
        }
    }

    private void AddMarkerChunksInBounds(BiomeComponent biome, Box2 localBounds, IBiomeMarkerLayer layer)
    {
        var enumerator = new ChunkIndicesEnumerator(localBounds, layer.Size);
        while (enumerator.MoveNext(out var chunkOrigin))
        {
            var chunks = _markerChunks[biome].GetOrNew(layer.ID);
            chunks.Add(chunkOrigin.Value * layer.Size);
        }
    }

    private static bool MoonlightMarkerRequestsComplete(
        Dictionary<string, HashSet<Vector2i>> requested,
        Dictionary<ProtoId<BiomeMarkerLayerPrototype>, HashSet<Vector2i>> loaded,
        Dictionary<string, HashSet<Vector2i>> pinned)
    {
        foreach (var (layer, chunks) in requested)
        {
            loaded.TryGetValue(layer, out var completed);
            pinned.TryGetValue(layer, out var retained);
            foreach (var chunk in chunks)
            {
                if (completed?.Contains(chunk) != true && retained?.Contains(chunk) != true)
                    return false;
            }
        }

        return true;
    }

    private void PruneMoonlightMarkerAreas(
        BiomeComponent biome,
        MoonlightBiomeStreamingComponent streaming,
        Dictionary<string, HashSet<Vector2i>>? requested)
    {
        _moonlightMarkerAreas.Clear();
        foreach (var (layer, markerChunks) in biome.LoadedMarkers)
        {
            var layerProto = ProtoManager.Index<BiomeMarkerLayerPrototype>(layer);
            foreach (var markerChunk in markerChunks)
            {
                if (requested != null && requested.TryGetValue(layer, out var active) &&
                    active.Contains(markerChunk))
                {
                    continue;
                }

                if (MoonlightMarkerAreaHasResidentChunk(biome, streaming, markerChunk, layerProto.Size))
                    continue;

                _moonlightMarkerAreas.Add((layer, markerChunk));
            }
        }

        foreach (var (layer, markerChunk) in _moonlightMarkerAreas)
        {
            if (biome.LoadedMarkers.TryGetValue(layer, out var loaded))
            {
                loaded.Remove(markerChunk);
                if (loaded.Count == 0)
                    biome.LoadedMarkers.Remove(layer);
            }

            var layerProto = ProtoManager.Index<BiomeMarkerLayerPrototype>(layer);
            if (MoonlightMarkerAreaHasModification(biome, markerChunk, layerProto.Size))
                streaming.PinnedMarkerAreas.GetOrNew(layer).Add(markerChunk);
            else
                RemoveMoonlightPendingMarkerArea(biome, layer, markerChunk, layerProto.Size);
        }
    }

    private static bool MoonlightMarkerAreaHasModification(
        BiomeComponent biome,
        Vector2i markerChunk,
        int markerSize)
    {
        var first = SharedMapSystem.GetChunkIndices(markerChunk, ChunkSize) * ChunkSize;
        var lastTile = markerChunk + new Vector2i(markerSize - 1, markerSize - 1);
        var last = SharedMapSystem.GetChunkIndices(lastTile, ChunkSize) * ChunkSize;
        for (var x = first.X; x <= last.X; x += ChunkSize)
        for (var y = first.Y; y <= last.Y; y += ChunkSize)
        {
            if (!biome.ModifiedTiles.TryGetValue(new Vector2i(x, y), out var modified))
                continue;

            foreach (var tile in modified)
            {
                if (tile.X >= markerChunk.X && tile.Y >= markerChunk.Y &&
                    tile.X <= lastTile.X && tile.Y <= lastTile.Y)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool MoonlightMarkerAreaHasResidentChunk(
        BiomeComponent biome,
        MoonlightBiomeStreamingComponent streaming,
        Vector2i markerChunk,
        int markerSize)
    {
        var first = SharedMapSystem.GetChunkIndices(markerChunk, ChunkSize) * ChunkSize;
        var lastTile = markerChunk + new Vector2i(markerSize - 1, markerSize - 1);
        var last = SharedMapSystem.GetChunkIndices(lastTile, ChunkSize) * ChunkSize;
        for (var x = first.X; x <= last.X; x += ChunkSize)
        for (var y = first.Y; y <= last.Y; y += ChunkSize)
        {
            var chunk = new Vector2i(x, y);
            if (biome.LoadedChunks.Contains(chunk) ||
                streaming.PartialLoads.ContainsKey(chunk) ||
                streaming.PartialUnloads.ContainsKey(chunk))
            {
                return true;
            }
        }

        return false;
    }

    private static void RemoveMoonlightPendingMarkerArea(
        BiomeComponent biome,
        string layer,
        Vector2i markerChunk,
        int markerSize)
    {
        var first = SharedMapSystem.GetChunkIndices(markerChunk, ChunkSize) * ChunkSize;
        var lastTile = markerChunk + new Vector2i(markerSize - 1, markerSize - 1);
        var last = SharedMapSystem.GetChunkIndices(lastTile, ChunkSize) * ChunkSize;
        for (var x = first.X; x <= last.X; x += ChunkSize)
        for (var y = first.Y; y <= last.Y; y += ChunkSize)
        {
            var chunk = new Vector2i(x, y);
            if (!biome.PendingMarkers.TryGetValue(chunk, out var layers) ||
                !layers.TryGetValue(layer, out var nodes))
            {
                continue;
            }

            nodes.RemoveAll(node =>
                SharedMapSystem.GetChunkIndices(node, markerSize) * markerSize == markerChunk);
            if (nodes.Count == 0)
                layers.Remove(layer);
            if (layers.Count == 0)
                biome.PendingMarkers.Remove(chunk);
        }
    }

    /// <summary>
    /// Advances one deterministic Moonlight marker-area snapshot. The generic biome path
    /// intentionally retains its original parallel, atomic <see cref="GetMarkerNodes"/> call.
    /// </summary>
    private void BuildMoonlightMarkerChunk(
        BiomeComponent component,
        EntityUid gridUid,
        MapGridComponent grid,
        int seed,
        Dictionary<string, HashSet<Vector2i>> markers,
        MoonlightBiomeStreamingComponent streaming)
    {
        var scan = streaming.MarkerAreaScan;
        if (scan != null && !MoonlightMarkerRequestExists(component, markers, scan, streaming))
        {
            DisposeMoonlightMarkerScan(scan);
            streaming.MarkerAreaScan = null;
            scan = null;
        }

        var continuation = scan != null;
        if (!TryBeginMoonlightBoundedOperation(continuation))
            return;

        if (scan == null)
        {
            var layerIndex = 0;
            foreach (var (layer, chunks) in markers)
            {
                layerIndex++;
                var found = false;
                var markerChunk = default(Vector2i);
                foreach (var candidate in chunks)
                {
                    if (component.LoadedMarkers.TryGetValue(layer, out var completed) && completed.Contains(candidate) ||
                        streaming.PinnedMarkerAreas.TryGetValue(layer, out var pinned) && pinned.Contains(candidate) ||
                        found && CompareMoonlightMarkerChunks(candidate, markerChunk) >= 0)
                    {
                        continue;
                    }

                    markerChunk = candidate;
                    found = true;
                }

                if (!found)
                    continue;

                var layerProto = ProtoManager.Index<BiomeMarkerLayerPrototype>(layer);
                var buffer = (int) (layerProto.Radius / 2f);
                var bounds = new Box2i(markerChunk + buffer, markerChunk + layerProto.Size - buffer);
                var count = (int) (bounds.Area / (layerProto.Radius * layerProto.Radius));
                count = Math.Min(count, layerProto.MaxCount);
                DebugTools.Assert(count > 0);

                scan = new MoonlightBiomeMarkerAreaScanState(
                    layer,
                    markerChunk,
                    component.ForcedMarkerLayers.Contains(layer),
                    bounds,
                    count,
                    seed + markerChunk.X * ChunkSize + markerChunk.Y + layerIndex);
                streaming.MarkerAreaScan = scan;
                break;
            }
        }

        if (scan == null)
            return;

        var layerPrototype = ProtoManager.Index<BiomeMarkerLayerPrototype>(scan.Layer);
        var cellsPerSlice = Math.Clamp(streaming.MarkerAreaCellsPerSlice, 1, MoonlightChunkCells);
        var totalCells = scan.Bounds.Width * scan.Bounds.Height;
        var processed = 0;
        var depth = MoonlightBiomeDepth(gridUid);

        while (scan.Phase == MoonlightBiomeMarkerAreaScanPhase.Scanning &&
               scan.NextCell < totalCells &&
               processed < cellsPerSlice)
        {
            var x = scan.NextCell / scan.Bounds.Height;
            var y = scan.NextCell % scan.Bounds.Height;
            var node = new Vector2i(scan.Bounds.Left + x, scan.Bounds.Bottom + y);
            ScanMoonlightMarkerNode(component, gridUid, grid, layerPrototype, scan, node, depth);
            scan.NextCell++;
            processed++;

            if (MoonlightStreamingBudgetExpired())
                return;
        }

        if (scan.Phase == MoonlightBiomeMarkerAreaScanPhase.Scanning)
        {
            if (scan.NextCell < totalCells)
                return;

            scan.Phase = MoonlightBiomeMarkerAreaScanPhase.Selecting;
            if (processed >= cellsPerSlice || MoonlightStreamingBudgetExpired())
                return;
        }

        if (!AdvanceMoonlightMarkerSelection(scan, layerPrototype, cellsPerSlice, ref processed))
            return;

        PublishMoonlightMarkerAreaScan(component, scan);
        DisposeMoonlightMarkerScan(scan);
        streaming.MarkerAreaScan = null;
    }

    private static void DisposeMoonlightMarkerScan(MoonlightBiomeMarkerAreaScanState? scan)
    {
        if (scan is not { SeedPickActive: true })
            return;

        scan.SeedEnumerator.Dispose();
        scan.SeedPickActive = false;
    }

    private static bool MoonlightMarkerRequestExists(
        BiomeComponent component,
        Dictionary<string, HashSet<Vector2i>> markers,
        MoonlightBiomeMarkerAreaScanState scan,
        MoonlightBiomeStreamingComponent streaming)
    {
        return markers.TryGetValue(scan.Layer, out var requested) &&
               requested.Contains(scan.MarkerChunk) &&
               (!streaming.PinnedMarkerAreas.TryGetValue(scan.Layer, out var pinned) ||
                !pinned.Contains(scan.MarkerChunk)) &&
               (!component.LoadedMarkers.TryGetValue(scan.Layer, out var completed) ||
                !completed.Contains(scan.MarkerChunk)) &&
               component.ForcedMarkerLayers.Contains(scan.Layer) == scan.Forced;
    }

    private static int CompareMoonlightMarkerChunks(Vector2i a, Vector2i b)
    {
        var result = a.X.CompareTo(b.X);
        return result != 0 ? result : a.Y.CompareTo(b.Y);
    }

    private void ScanMoonlightMarkerNode(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        BiomeMarkerLayerPrototype layerProto,
        MoonlightBiomeMarkerAreaScanState scan,
        Vector2i node,
        int depth)
    {
        var replaceable = GetMoonlightReplaceableMarkerEntity(biome, gridUid, grid, node, depth);
        MoonlightBiomeMarkerCellState? marker = null;
        var chunk = SharedMapSystem.GetChunkIndices(node, ChunkSize) * ChunkSize;
        if (_moonlightStreamingQuery.TryComp(gridUid, out var streaming) &&
            streaming.MarkerCells.TryGetValue(chunk, out var markerCells) &&
            markerCells.TryGetValue(node, out var candidateMarker) &&
            candidateMarker.Layer == scan.Layer && candidateMarker.MarkerChunk == scan.MarkerChunk)
        {
            marker = candidateMarker;
        }

        var enumerator = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, node);
        EntityUid? existing = null;
        while (enumerator.MoveNext(out var anchored))
        {
            if (marker != null && marker.Entities.Contains(anchored.Value))
            {
                replaceable = anchored.Value;
                existing = anchored.Value;
                continue;
            }

            if (anchored == replaceable)
            {
                existing = anchored;
                continue;
            }

            existing = anchored;
            break;
        }

        if (!scan.Forced && existing != null && existing != replaceable)
            return;

        TryGetEntity(node, biome, (gridUid, grid), out var proto);
        if (layerProto.EntityMask.Count > 0 &&
            (proto == null || !layerProto.EntityMask.ContainsKey(proto)))
        {
            return;
        }

        if (proto != null && layerProto.Prototype != null)
            return;

        DebugTools.Assert(layerProto.EntityMask.Count == 0 || !string.IsNullOrEmpty(proto));
        scan.RemainingTiles.Add(node);
        scan.NodeEntities.Add(node, existing);
        scan.NodeMasks.Add(node, proto);
        if (replaceable != EntityUid.Invalid)
            scan.ReplaceableEntities.Add(node, replaceable);
    }

    private EntityUid GetMoonlightReplaceableMarkerEntity(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i node,
        int depth)
    {
        var chunk = SharedMapSystem.GetChunkIndices(node, ChunkSize) * ChunkSize;
        if (!biome.LoadedEntities.TryGetValue(chunk, out var loaded))
            return EntityUid.Invalid;

        foreach (var (entity, tile) in loaded)
        {
            if (tile != node || Deleted(entity) ||
                !_xformQuery.TryGetComponent(entity, out var xform) || !xform.Anchored ||
                _mapSystem.LocalToTile(gridUid, grid, xform.Coordinates) != node ||
                MoonlightHasPersistentBiomeDependent(gridUid, grid, node, entity) ||
                !MoonlightCanUnloadBiomeEntity(gridUid, entity, depth))
            {
                continue;
            }

            return entity;
        }

        return EntityUid.Invalid;
    }

    /// <summary>
    /// Advances the seeded selection used by <see cref="GetMarkerNodes"/> without changing its
    /// random draw order. HashSet seed lookup is deliberately resumed through its enumerator:
    /// Enumerable-style random selection can otherwise hide an O(area) walk in a single tick.
    /// </summary>
    private bool AdvanceMoonlightMarkerSelection(
        MoonlightBiomeMarkerAreaScanState scan,
        BiomeMarkerLayerPrototype layerProto,
        int maxOperations,
        ref int processed)
    {
        while (scan.GroupIndex < scan.Count)
        {
            if (processed >= maxOperations)
                return false;

            if (!scan.GroupStarted)
            {
                scan.GroupRemaining = scan.Random.Next(layerProto.MinGroupSize, layerProto.MaxGroupSize + 1);
                scan.GroupStarted = true;
                processed++;

                if (processed >= maxOperations || MoonlightStreamingBudgetExpired())
                    return false;
            }

            if (scan.GroupRemaining <= 0 ||
                scan.Frontier.Count == 0 && scan.RemainingTiles.Count == 0)
            {
                if (scan.GroupRemaining > 0)
                    Log.Warning("Found remaining group size for ore veins!");

                scan.Frontier.Clear();
                scan.GroupRemaining = 0;
                scan.GroupStarted = false;
                scan.GroupIndex++;
                processed++;

                if (processed >= maxOperations || MoonlightStreamingBudgetExpired())
                    return scan.GroupIndex >= scan.Count;

                continue;
            }

            if (scan.Frontier.Count == 0)
            {
                if (!scan.SeedPickActive)
                {
                    scan.SeedPickTarget = scan.Random.Next(scan.RemainingTiles.Count);
                    scan.SeedPickCursor = 0;
                    scan.SeedEnumerator = scan.RemainingTiles.GetEnumerator();
                    scan.SeedPickActive = true;
                }

                if (!scan.SeedEnumerator.MoveNext())
                {
                    DisposeMoonlightMarkerScan(scan);
                    throw new InvalidOperationException("Moonlight marker seed enumeration ended before its selected index.");
                }

                var startNode = scan.SeedEnumerator.Current;
                var selected = scan.SeedPickCursor++ == scan.SeedPickTarget;
                processed++;
                if (selected)
                {
                    DisposeMoonlightMarkerScan(scan);
                    scan.RemainingTiles.Remove(startNode);
                    scan.Frontier.Clear();
                    scan.Frontier.Add(startNode);
                }

                if (processed >= maxOperations || MoonlightStreamingBudgetExpired())
                    return false;

                continue;
            }

            var frontierIndex = scan.Random.Next(scan.Frontier.Count);
            var node = scan.Frontier[frontierIndex];
            scan.Frontier.RemoveSwap(frontierIndex);
            scan.RemainingTiles.Remove(node);

            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
            {
                var neighbor = new Vector2i(node.X + x, node.Y + y);
                if (scan.Frontier.Contains(neighbor) || !scan.RemainingTiles.Contains(neighbor))
                    continue;

                scan.Frontier.Add(neighbor);
            }

            var chunkOrigin = SharedMapSystem.GetChunkIndices(node, ChunkSize) * ChunkSize;
            scan.PendingMarkers.GetOrNew(chunkOrigin).GetOrNew(scan.Layer).Add(node);
            scan.GroupRemaining--;

            if (scan.NodeEntities.TryGetValue(node, out var existing) &&
                existing is { } existingUid &&
                (!scan.ReplaceableEntities.TryGetValue(node, out var replaceable) || existingUid != replaceable))
            {
                scan.EntitiesToDelete.Add(existingUid);
            }

            processed++;
            if (processed >= maxOperations || MoonlightStreamingBudgetExpired())
                return false;
        }

        return true;
    }

    /// <summary>
    /// Publishes a completed marker snapshot atomically. Until this point cancellation has no
    /// gameplay-visible effects, which is important because view requests are rebuilt each tick.
    /// </summary>
    private void PublishMoonlightMarkerAreaScan(
        BiomeComponent component,
        MoonlightBiomeMarkerAreaScanState scan)
    {
        foreach (var entity in scan.EntitiesToDelete)
        {
            if (!Deleted(entity))
                Del(entity);
        }

        if (!component.LoadedMarkers.TryGetValue(scan.Layer, out var completed))
        {
            completed = new HashSet<Vector2i>();
            component.LoadedMarkers.Add(scan.Layer, completed);
        }
        completed.Add(scan.MarkerChunk);

        foreach (var (chunkOrigin, layers) in scan.PendingMarkers)
        {
            var destination = component.PendingMarkers.GetOrNew(chunkOrigin);
            foreach (var (layer, nodes) in layers)
                destination[layer] = nodes;
        }
    }

    /// <summary>
    /// Gets the marker nodes for the specified area.
    /// </summary>
    /// <param name="emptyTiles">Should we include empty tiles when determine markers (e.g. if they are yet to be loaded)</param>

    /// <summary>
    /// Applies at most <paramref name="maxNodes"/> precomputed marker nodes. Moonlight streaming
    /// uses the bounded form for already-loaded and background chunks; generic biomes retain the
    /// original all-at-once behavior through <see cref="LoadChunkMarkers"/>.
    /// </summary>
    private int LoadChunkMarkerNodes(
        BiomeComponent component,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        int seed,
        int maxNodes)
    {
        if (maxNodes <= 0 || !component.PendingMarkers.TryGetValue(chunk, out var layers))
            return 0;

        if (!component.ModifiedTiles.TryGetValue(chunk, out var modified))
        {
            modified = _tilePool.Get();
            component.ModifiedTiles.Add(chunk, modified);
        }

        var processed = 0;
        var moonlightStreaming = _moonlightStreamingQuery.TryComp(gridUid, out var streaming);
        _moonlightMarkerLayers.Clear();
        foreach (var (layer, nodes) in layers)
        {
            var layerProto = ProtoManager.Index<BiomeMarkerLayerPrototype>(layer);
            var count = Math.Min(nodes.Count, maxNodes - processed);
            var consumed = 0;

            while (consumed < count)
            {
                var node = nodes[consumed];
                if (!modified.Contains(node))
                {
                    var hasMarker = moonlightStreaming &&
                                    streaming!.MarkerCells.TryGetValue(chunk, out var existingMarkers) &&
                                    existingMarkers.ContainsKey(node);
                    if (!hasMarker)
                    {
                        if (moonlightStreaming &&
                            !TryRemoveMoonlightMarkerBaseline(component, gridUid, grid, chunk, node))
                        {
                            modified.Add(node);
                        }
                        else
                        {
                            if (TryGetBiomeTile(node, component.Layers, seed, (gridUid, grid), out var tile))
                            {
                                SetMoonlightBiomeTile(gridUid, grid, node, tile.Value);
                            }

                            string? prototype;

                            if (TryGetEntity(node, component, (gridUid, grid), out var proto) &&
                                layerProto.EntityMask.TryGetValue(proto, out var maskedProto))
                            {
                                prototype = maskedProto;
                            }
                            else
                            {
                                prototype = layerProto.Prototype;
                            }

                            if (moonlightStreaming && prototype != null)
                            {
                                var marker = new MoonlightBiomeMarkerCellState
                                {
                                    Layer = layer,
                                    Prototype = prototype,
                                    MarkerChunk = SharedMapSystem.GetChunkIndices(node, layerProto.Size) * layerProto.Size,
                                };
                                var markerCells = streaming!.MarkerCells.GetOrNew(chunk);
                                markerCells[node] = marker;
                                component.LoadedEntities.TryGetValue(chunk, out var loaded);
                                try
                                {
                                    loaded = SpawnMoonlightBiomeMarkerEntity(
                                        prototype,
                                        gridUid,
                                        grid,
                                        node,
                                        loaded,
                                        marker);
                                }
                                catch
                                {
                                    markerCells.Remove(node);
                                    if (markerCells.Count == 0)
                                        streaming.MarkerCells.Remove(chunk);
                                    throw;
                                }

                                if (loaded is { Count: > 0 })
                                    component.LoadedEntities[chunk] = loaded;
                                else
                                    component.LoadedEntities.Remove(chunk);
                            }
                        }
                    }
                }

                consumed++;
                if (moonlightStreaming && MoonlightStreamingBudgetExpired())
                    break;
            }

            if (consumed > 0)
            {
                nodes.RemoveRange(0, consumed);
                processed += consumed;
            }

            if (nodes.Count == 0)
                _moonlightMarkerLayers.Add(layer);
            if (processed >= maxNodes || moonlightStreaming && MoonlightStreamingBudgetExpired())
                break;
        }

        foreach (var layer in _moonlightMarkerLayers)
            layers.Remove(layer);

        if (modified.Count == 0)
        {
            component.ModifiedTiles.Remove(chunk);
            _tilePool.Return(modified);
        }

        if (layers.Count == 0)
            component.PendingMarkers.Remove(chunk);

        return processed;
    }
}
