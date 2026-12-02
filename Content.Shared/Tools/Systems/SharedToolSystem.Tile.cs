using Content.Shared.Database;
using Content.Shared._Funkystation.Footprints;
using Content.Shared.Fluids.Components;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Tools.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;

namespace Content.Shared.Tools.Systems;

public abstract partial class SharedToolSystem
{
    [Dependency] private INetManager _net = default!;

    public void InitializeTile()
    {
        SubscribeLocalEvent<ToolTileCompatibleComponent, AfterInteractEvent>(OnToolTileAfterInteract);
        SubscribeLocalEvent<ToolTileCompatibleComponent, TileToolDoAfterEvent>(OnToolTileComplete);
    }

    private void OnToolTileAfterInteract(Entity<ToolTileCompatibleComponent> ent, ref AfterInteractEvent args)
    {
        if (args.Handled || (args.Target != null && !HasComp<PuddleComponent>(args.Target) && !HasComp<FootprintComponent>(args.Target) && !IsSubfloorCovered(args.Target.Value))) // Starlight
            return;

        args.Handled = UseToolOnTile((ent, ent, null), args.User, args.ClickLocation);
    }

    private void OnToolTileComplete(Entity<ToolTileCompatibleComponent> ent, ref TileToolDoAfterEvent args)
    {
        var comp = ent.Comp;
        if (args.Handled || args.Cancelled)
            return;

        if (!TryComp<ToolComponent>(ent, out var tool))
            return;

        var gridUid = GetEntity(args.Grid);
        if (!TryComp<MapGridComponent>(gridUid, out var grid))
        {
            Log.Error("Attempted use tool on a non-existent grid?");
            return;
        }

        var tileRef = _maps.GetTileRef(gridUid, grid, args.GridTile);
        var coords = _maps.ToCoordinates(tileRef, grid);
        if (comp.RequiresUnobstructed && _turfs.IsTileBlocked(gridUid, tileRef.GridIndices, CollisionGroup.MobMask, ignored: uid => IsSubfloorCovered(uid))) // Starlight
            return;

        // Moonlight-Start
        if (!TryDeconstructWithToolQualities(tileRef, tool.Qualities, ent.Owner, args.User))
            return;
        // Moonlight-End

        AdminLogger.Add(
            LogType.LatticeCut,
            LogImpact.Medium,
            $"{ToPrettyString(args.User):player} used {ToPrettyString(ent)} to edit the tile at {coords}");
        args.Handled = true;
    }

    private bool UseToolOnTile(Entity<ToolTileCompatibleComponent?, ToolComponent?> ent, EntityUid user, EntityCoordinates clickLocation)
    {
        if (!Resolve(ent, ref ent.Comp1, ref ent.Comp2, false))
            return false;

        var comp = ent.Comp1!;
        var tool = ent.Comp2!;

        if (!_maps.TryFindGridAt(_transformSystem.ToMapCoordinates(clickLocation), out var gridUid, out var mapGrid))
            return false;

        var tileRef = _maps.GetTileRef(gridUid, mapGrid, clickLocation);
        var tileDef = (ContentTileDefinition) _tileDefManager[tileRef.Tile.TypeId];

        if (!tool.Qualities.Overlaps(tileDef.DeconstructTools))
            return false;

        if (string.IsNullOrWhiteSpace(tileDef.BaseTurf))
            return false;

        // Moonlight-Start
        if (!CanDigMoonlightTile(tileRef, tool.Qualities, ent.Owner, user))
            return false;
        // Moonlight-End

        if (comp.RequiresUnobstructed && _turfs.IsTileBlocked(gridUid, tileRef.GridIndices, CollisionGroup.MobMask, ignored: uid => IsSubfloorCovered(uid))) // Starlight
            return false;

        var coordinates = _maps.GridTileToLocal(gridUid, mapGrid, tileRef.GridIndices);
        if (!InteractionSystem.InRangeUnobstructed(user, coordinates, popup: false))
            return false;

        var args = new TileToolDoAfterEvent(GetNetEntity(gridUid), tileRef.GridIndices);
        UseTool(ent, user, ent, comp.Delay, tool.Qualities, args, out _, toolComponent: tool);
        return true;
    }

    // Moonlight-Start
    public bool TryDeconstructWithToolQualities(
        TileRef tileRef,
        HashSet<ProtoId<ToolQualityPrototype>> withToolQualities,
        EntityUid? toolUid = null,
        EntityUid? user = null)
    // Moonlight-End
    {
        // Moonlight-Start
        if (!CanDigMoonlightTile(tileRef, withToolQualities, toolUid, user))
            return false;
        // Moonlight-End

        var tileDef = (ContentTileDefinition) _tileDefManager[tileRef.Tile.TypeId];
        if (withToolQualities.Overlaps(tileDef.DeconstructTools))
        {
            // don't do this on the client or else the tile entity spawn mispredicts and looks horrible
            var deconstructed = _net.IsClient || _tiles.DeconstructTile(tileRef); // Moonlight-Edit z-levels digging
            // Moonlight-Start z-levels digging
            if (deconstructed &&
                !_net.IsClient &&
                tileDef.DeconstructTools.Contains(DiggingQuality) &&
                withToolQualities.Contains(DiggingQuality) &&
                TryComp<MapGridComponent>(tileRef.GridUid, out var grid) &&
                _maps.GetTileRef(tileRef.GridUid, grid, tileRef.GridIndices).Tile.IsEmpty)
            {
                RaiseLocalEvent(new MoonlightDiggingTileDeconstructedEvent(tileRef.GridUid, tileRef.GridIndices));
            }

            return deconstructed;
            // Moonlight-End
        }
        return false;
    }
}
