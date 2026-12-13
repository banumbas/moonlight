// Namespace does not match folder structure
#pragma warning disable IDE0130
using System.Diagnostics.CodeAnalysis;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes.Layers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Noise;

namespace Content.Shared.Parallax.Biomes;

/// <summary>
/// Moonlight-specific biome extensions for conditional tile layers and optional distance masks.
/// </summary>
public abstract partial class SharedBiomeSystem
{
    private bool IsNextToMoonlightBiomeOpening(Vector2i indices, List<IBiomeLayer> layers, int seed)
    {
        return IsOpening(indices + new Vector2i(1, 0)) || IsOpening(indices + new Vector2i(-1, 0)) ||
               IsOpening(indices + new Vector2i(0, 1)) || IsOpening(indices + new Vector2i(0, -1));

        bool IsOpening(Vector2i neighbor) =>
            TryGetTile(neighbor, layers, seed, (Entity<MapGridComponent>?) null, out var tile) && tile.Value.IsEmpty;
    }

    /// <summary>
    /// Gets the underlying biome tile, including Moonlight conditional layers,
    /// while ignoring any existing tile that may be present on the destination grid.
    /// </summary>
    public bool TryGetTile(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int seed,
        Entity<MapGridComponent>? grid,
        [NotNullWhen(true)] out Tile? tile)
    {
        return TryGetTileMoonlightInternal(indices,
            layers,
            seed,
            grid,
            layers.Count,
            out tile);
    }

    private bool TryGetBiomeTileMoonlightInternal(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int seed,
        Entity<MapGridComponent>? grid,
        int layerCount,
        [NotNullWhen(true)] out Tile? tile)
    {
        if (grid is { } gridEnt &&
            _map.TryGetTileRef(gridEnt, gridEnt.Comp, indices, out var tileRef) &&
            !tileRef.Tile.IsEmpty)
        {
            tile = tileRef.Tile;
            return true;
        }

        return TryGetTileMoonlightInternal(indices, layers, seed, grid, layerCount, out tile);
    }

    private bool TryGetTileMoonlightInternal(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int seed,
        Entity<MapGridComponent>? grid,
        int layerCount,
        [NotNullWhen(true)] out Tile? tile)
    {
        for (var i = layerCount - 1; i >= 0; i--)
        {
            var layer = layers[i];
            if (layer is not (BiomeTileLayer or BiomeMetaLayer))
                continue;

            var threshold = layer is BiomeTileLayer tileLayer
                ? GetMoonlightThreshold(tileLayer, indices)
                : layer.Threshold;
            if (threshold == null)
                continue;

            var noise = GetNoise(layer.Noise, seed);
            var value = noise.GetNoise(indices.X, indices.Y);
            value = layer.Invert ? -value : value;

            if (value < threshold.Value)
                continue;

            if (layer is BiomeMetaLayer meta)
            {
                var metaLayers = ProtoManager.Index<BiomeTemplatePrototype>(meta.Template).Layers;
                if (TryGetBiomeTileMoonlightInternal(indices,
                        metaLayers,
                        seed,
                        grid,
                        metaLayers.Count,
                        out tile))
                {
                    return true;
                }

                continue;
            }

            var candidate = (BiomeTileLayer) layer;
            if (!IsMoonlightTileAllowed(indices, layers, i, seed, grid, candidate))
                continue;

            tile = CreateMoonlightTile(indices, noise, ProtoManager.Index(candidate.Tile), candidate.Variants);
            return true;
        }

        tile = null;
        return false;
    }

    private Tile CreateMoonlightTile(
        Vector2i indices,
        FastNoiseLite noise,
        ContentTileDefinition tileDef,
        List<byte>? variants)
    {
        byte variant = 0;
        var variantCount = variants?.Count ?? tileDef.Variants;
        if (variantCount > 1)
        {
            var variantValue = (noise.GetNoise(indices.X * 8, indices.Y * 8, variantCount) + 1f) * 100;
            variant = _tile.PickVariant(tileDef, (int) variantValue);
        }

        return new Tile(tileDef.TileId, variant);
    }

    private static float? GetMoonlightThreshold(BiomeTileLayer layer, Vector2i sampleIndices)
    {
        var threshold = layer.Threshold;
        if (layer.MinDistance <= 0f)
            return threshold;

        var fadeStart = layer.MinDistance;
        var fadeEnd = MathF.Max(0f, fadeStart - 100f);
        var distanceSquared = (float) sampleIndices.X * sampleIndices.X +
            (float) sampleIndices.Y * sampleIndices.Y;

        if (distanceSquared < fadeEnd * fadeEnd)
            return null;

        if (distanceSquared < fadeStart * fadeStart)
        {
            // Sqrt is only needed inside the narrow fade band. Almost every streamed cave tile is
            // outside it, so the common generation path stays multiplication-only.
            var distance = MathF.Sqrt(distanceSquared);
            // Make caves disappear gradually toward the colony instead of at a hard circle.
            var progress = 1f - ((distance - fadeEnd) / (fadeStart - fadeEnd));
            threshold += progress * 2.5f;
        }

        return threshold;
    }

    private bool IsMoonlightTileAllowed(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int layerIndex,
        int seed,
        Entity<MapGridComponent>? grid,
        BiomeTileLayer layer)
    {
        if (layer.AllowedTiles is not { Count: > 0 })
            return true;

        if (!TryGetBiomeTileMoonlightInternal(indices,
                layers,
                seed,
                grid,
                layerIndex,
                out var underlyingTile))
            return false;

        var tileId = TileDefManager[underlyingTile.Value.TypeId].ID;
        foreach (var allowedTile in layer.AllowedTiles)
        {
            if (allowedTile.Id == tileId)
                return true;
        }

        return false;
    }
}
