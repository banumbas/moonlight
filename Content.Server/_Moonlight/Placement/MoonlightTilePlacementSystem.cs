using Content.Server.Sandbox;
using Content.Shared._Starlight.Random;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Placement;

namespace Content.Server._Moonlight.Placement;

/// <summary>Applies tile variant weights to tiles painted with the editor.</summary>
public sealed partial class MoonlightTilePlacementSystem : EntitySystem
{
    [Dependency] private ITileDefinitionManager _tileDefinitions = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private EntityQuery<MapGridComponent> _gridQuery = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlacementTileEvent>(OnTilePlaced, before: [typeof(SandboxSystem)]);
    }

    private void OnTilePlaced(PlacementTileEvent ev)
    {
        var tileType = ev.TileType;
        if (tileType <= 0 ||
            !_tileDefinitions.TryGetDefinition(tileType, out var definition) ||
            definition is not ContentTileDefinition { Variants: > 1 } tileDefinition)
        {
            return;
        }

        if (!TryGetPaintedTile(ev.Coordinates, out var grid, out var tileRef))
            return;

        var painted = tileRef.Tile;
        if (painted.TypeId != tileType || painted.Variant != 0)
            return;

        // Painting the same cell again should keep its variant.
        var indices = tileRef.GridIndices;
        var roll = DeterministicRandom.Roll(grid.Owner.Id, indices.X, indices.Y, tileType);
        var variant = TileSystem.PickVariantFromRoll(tileDefinition, roll);
        if (variant == 0)
            return;

        var tile = new Tile(tileType, painted.Flags, variant, painted.RotationMirroring);
        _map.SetTile(grid.Owner, grid.Comp, indices, tile);
    }

    private bool TryGetPaintedTile(EntityCoordinates coordinates, out Entity<MapGridComponent> grid, out TileRef tile)
    {
        var uid = coordinates.EntityId;
        if (_gridQuery.TryComp(uid, out var component) &&
            _map.TryGetTileRef(uid, component, coordinates, out tile) &&
            !tile.Tile.IsEmpty)
        {
            grid = (uid, component);
            return true;
        }

        // SetTile can split the painted cell onto a new grid before this event.
        if (_map.TryFindGridAt(_transform.ToMapCoordinates(coordinates), out uid, out component))
        {
            grid = (uid, component);
            return _map.TryGetTileRef(uid, component, coordinates, out tile);
        }

        grid = default;
        tile = default;
        return false;
    }
}
