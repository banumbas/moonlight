using System.Diagnostics.CodeAnalysis;
using Content.Shared._Starlight.Random;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes.Layers;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Noise;

#pragma warning disable IDE0130
namespace Content.Shared.Parallax.Biomes;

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
    /// Gets the generated biome tile, ignoring the current tile on the grid.
    /// </summary>
    public bool TryGetTile(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int seed,
        Entity<MapGridComponent>? grid,
        [NotNullWhen(true)] out Tile? tile)
    {
        return TryGetTileFromLayers(indices, layers, seed, grid, layers.Count, out tile);
    }

    private bool TryGetTileBelow(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int seed,
        Entity<MapGridComponent>? grid,
        int layerIndex,
        [NotNullWhen(true)] out Tile? tile)
    {
        if (grid is { } gridEnt &&
            _map.TryGetTileRef(gridEnt, gridEnt.Comp, indices, out var tileRef) &&
            !tileRef.Tile.IsEmpty)
        {
            tile = tileRef.Tile;
            return true;
        }

        return TryGetTileFromLayers(indices, layers, seed, grid, layerIndex, out tile);
    }

    private bool TryGetTileFromLayers(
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
                ? GetLayerThreshold(tileLayer, indices)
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
                if (TryGetBiomeTile(indices, metaLayers, seed, grid, out tile))
                    return true;

                continue;
            }

            var candidate = (BiomeTileLayer) layer;
            if (!IsTileAllowed(indices, layers, i, seed, grid, candidate))
                continue;

            tile = CreateBiomeTile(indices, noise, ProtoManager.Index(candidate.Tile), candidate.Variants);
            return true;
        }

        tile = null;
        return false;
    }

    /// <summary>
    /// Tile history stores only the type. Restore its variant when the generated terrain still matches.
    /// </summary>
    internal Tile GetRestoredTile(EntityUid gridUid, Vector2i indices, ContentTileDefinition previous)
    {
        if (previous.NaturalTerrain && previous.Variants > 1 &&
            TryComp<BiomeComponent>(gridUid, out var biome) && biome.Enabled &&
            TryGetTile(indices, biome.Layers, biome.Seed, (Entity<MapGridComponent>?) null, out var generated) &&
            generated.Value.TypeId == previous.TileId)
        {
            return generated.Value;
        }

        return new Tile(previous.TileId);
    }

    private static Tile CreateBiomeTile(
        Vector2i indices,
        FastNoiseLite noise,
        ContentTileDefinition tileDef,
        List<byte>? variants)
    {
        if (tileDef.Variants <= 1)
            return new Tile(tileDef.TileId);

        // FastNoiseLite's coordinate primes keep variants stable across chunk reloads.
        var seed = unchecked(noise.GetSeed() + indices.X * 501125321 + indices.Y * 1136930381);
        var roll = DeterministicRandom.Roll(seed);
        var variant = variants is { Count: > 0 }
            ? variants[Math.Min((int) (roll * variants.Count), variants.Count - 1)]
            : TileSystem.PickVariantFromRoll(tileDef, roll);

        return new Tile(tileDef.TileId, variant: variant);
    }

    private static float? GetLayerThreshold(BiomeTileLayer layer, Vector2i sampleIndices)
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
            // Fade out caves as they approach the colony.
            var distance = MathF.Sqrt(distanceSquared);
            var progress = 1f - ((distance - fadeEnd) / (fadeStart - fadeEnd));
            threshold += progress * 2.5f;
        }

        return threshold;
    }

    private bool IsTileAllowed(
        Vector2i indices,
        List<IBiomeLayer> layers,
        int layerIndex,
        int seed,
        Entity<MapGridComponent>? grid,
        BiomeTileLayer layer)
    {
        if (layer.AllowedTiles is not { Count: > 0 })
            return true;

        if (!TryGetTileBelow(indices, layers, seed, grid, layerIndex, out var underlyingTile))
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
