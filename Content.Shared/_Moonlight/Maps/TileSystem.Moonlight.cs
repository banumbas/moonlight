using System.Diagnostics.CodeAnalysis;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Prototypes;

#pragma warning disable IDE0130
namespace Content.Shared.Maps;

public sealed partial class TileSystem
{
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private SharedBiomeSystem _biome = default!;

    // Map loading resolves aliases only for visible tiles. Support checks also read buried layers.
    private void OnTileHistoryInit(Entity<TileHistoryComponent> ent, ref ComponentInit args)
    {
        var changed = false;
        foreach (var chunk in ent.Comp.ChunkHistory.Values)
        {
            if (!ResolveTileAliases(chunk))
                continue;

            chunk.LastModified = _timing.CurTick;
            changed = true;
        }

        if (changed)
            Dirty(ent);
    }

    private bool ResolveTileAliases(TileHistoryChunk chunk)
    {
        var changed = false;
        foreach (var stack in chunk.History.Values)
        {
            for (var i = 0; i < stack.Count; i++)
            {
                if (!TryResolveHistoryTile(stack[i], out var tile) || stack[i].Id == tile.ID)
                    continue;

                stack[i] = tile.ID;
                changed = true;
            }
        }

        return changed;
    }

    private bool TryResolveHistoryTile(ProtoId<ContentTileDefinition> id,
        [NotNullWhen(true)] out ContentTileDefinition? tile)
    {
        tile = null;
        if (string.IsNullOrEmpty(id.Id))
            return false;

        if (!_tileDefinitionManager.TryGetDefinition(id.Id, out var definition) &&
            _prototype.TryIndex<TileAliasPrototype>(id.Id, out var alias) &&
            !string.IsNullOrEmpty(alias.Target))
        {
            _tileDefinitionManager.TryGetDefinition(alias.Target, out definition);
        }

        tile = definition as ContentTileDefinition;
        return tile != null;
    }

    /// <summary>
    /// Picks a placement variant using a roll in [0, 1].
    /// </summary>
    public static byte PickVariantFromRoll(ContentTileDefinition tile, float roll)
    {
        var weights = tile.PlacementVariants;
        var totalWeight = 0f;
        foreach (var weight in weights)
            totalWeight += weight;

        var targetWeight = roll * totalWeight;
        var accumulated = 0f;
        for (byte i = 0; i < weights.Length; i++)
        {
            accumulated += weights[i];
            if (weights[i] > 0 && accumulated >= targetWeight)
                return i;
        }

        throw new InvalidOperationException($"Invalid placement variant weights for tile {tile.ID}!");
    }
}
