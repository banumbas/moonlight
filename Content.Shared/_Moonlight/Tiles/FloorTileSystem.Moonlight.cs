using System.Numerics;
using Content.Shared._Moonlight.Planet;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Stacks;
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Shared.Tiles;

public sealed partial class FloorTileSystem
{
    [Dependency] private MoonlightPlanetSystem _planet = default!;

    private Vector2i PrepareFloorPlacement(EntityCoordinates location, MapGridComponent? grid)
    {
        if (grid == null)
            return Vector2i.Zero;

        var indices = _map.CoordinatesToTile(location.EntityId, grid, location);
        PrepareFloorPlacement(location.EntityId, indices);
        return indices;
    }

    internal void PrepareFloorPlacement(EntityUid gridUid, Vector2i tile)
    {
        if (!_netManager.IsServer)
            return;

        var prepare = new MoonlightPrepareFloorPlacementEvent(tile);
        RaiseLocalEvent(gridUid, ref prepare);
    }

    private void TryPlaceFloorTile(
        Entity<StackComponent?> stack,
        AfterInteractEvent args,
        List<ProtoId<ContentTileDefinition>> outputs,
        SoundSpecifier placeSound,
        EntityCoordinates location,
        MapCoordinates map,
        MapGridComponent? mapGrid,
        Vector2i indices)
    {
        var gridUid = location.EntityId;
        ContentTileDefinition? ground = null;
        if (mapGrid != null)
        {
            if (!CanPlaceTile((gridUid, mapGrid), indices, args.User, args.User))
                return;

            ground = _turf.GetContentTileDefinition(_map.GetTileRef(gridUid, mapGrid, indices));
        }

        var tile = SelectOutput(outputs, ground);
        if (tile == null)
            return;

        if (mapGrid == null && !CanStartNewGrid(location, args.User))
            return;

        if (!_stackSystem.TryUse(stack, 1))
            return;

        args.Handled = true;
        if (mapGrid != null)
        {
            PlaceAt(args.User, gridUid, mapGrid, location, tile.TileId, placeSound);
            return;
        }

        if (_netManager.IsClient)
            return;

        var grid = _map.CreateGridEntity(map.MapId);
        _transform.SetWorldPosition((grid, Transform(grid)), map.Position);
        var origin = new EntityCoordinates(grid, Vector2.Zero);
        PlaceAt(args.User, grid, grid.Comp, origin, tile.TileId, placeSound, grid.Comp.TileSize / 2f);
    }

    private ContentTileDefinition? SelectOutput(
        List<ProtoId<ContentTileDefinition>> outputs,
        ContentTileDefinition? ground)
    {
        ContentTileDefinition? fallback = null;
        foreach (var output in outputs)
        {
            var tile = (ContentTileDefinition) _tileDefinitionManager[output];
            if (CanPlaceOn(tile, ground))
                return tile;

            // Prefer explicit recipes over plating on legacy subfloors such as basalt.
            if (tile.ID == "Plating" && ground is { IsSubFloor: true, MapAtmosphere: false, ID: not "Plating" })
                fallback = tile;
        }

        return fallback;
    }

    internal static bool CanPlaceOn(ContentTileDefinition tile, ContentTileDefinition? ground)
    {
        if (ground == null)
            return tile.BaseTurf == ContentTileDefinition.SpaceID;

        if (tile.BaseTurf == ground.ID || tile.BaseWhitelist.Contains(ground.ID))
            return true;

        return tile.ID is "Plating" or "PlatingRCD" &&
               ground is { NaturalTerrain: true, IsSubFloor: true, MapAtmosphere: false };
    }

    internal bool CanStartNewGrid(EntityCoordinates location, EntityUid user)
    {
        if (_planet.CanStartNewGrid(Transform(location.EntityId).MapUid))
            return true;

        PopupExtendGrid(user);
        return false;
    }

    internal bool CanPlaceTile(
        Entity<MapGridComponent> grid,
        Vector2i indices,
        EntityUid target,
        EntityUid user,
        bool showPopup = true)
    {
        if (!_planet.CanPlaceTile(grid, indices))
        {
            if (showPopup)
                PopupExtendGrid(user);

            return false;
        }

        if (CanPlaceTile(grid.Owner, grid.Comp, indices, out var reason))
            return true;

        if (showPopup)
            _popup.PopupClient(reason, target, user);

        return false;
    }

    private void PopupExtendGrid(EntityUid user)
    {
        // Grid and streamed terrain state may differ on the client during prediction.
        if (_netManager.IsServer)
            _popup.PopupEntity(Loc.GetString("moonlight-floor-placement-extend-grid"), user, user);
    }
}
