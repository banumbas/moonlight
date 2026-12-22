/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.Light.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Moonlight.ZLevels.Roof;

public sealed partial class MoonlightZLevelsRoofSystem
{
    private readonly HashSet<Vector2i> _movedGridColumns = new();

    private void InitMaps()
    {
        SubscribeLocalEvent<MoonlightZMapNetworkComponent, MoonlightZLevelMapNetworkUpdatedEvent>(OnMapNetworkUpdated);
        SubscribeLocalEvent<MoonlightZMapComponent, MoonlightMapRemovedFromZNetworkEvent>(OnMapRemovedFromNetwork);
        SubscribeLocalEvent<MoonlightZLevelRoofComponent, ComponentStartup>(OnMapRoofGridStartup);
        SubscribeLocalEvent<GridStartupEvent>(OnMapGridStartup);
        SubscribeLocalEvent<GridRemovalEvent>(OnMapGridRemoved);
        Xform.OnGlobalMoveEvent += OnMapGridMoved;
    }

    private void OnMapNetworkUpdated(Entity<MoonlightZMapNetworkComponent> ent, ref MoonlightZLevelMapNetworkUpdatedEvent args)
    {
        RecalculateMapRoofs(ent);
        _planetaryLighting.TrySynchronizePlanetaryLighting(ent);
    }

    private void OnMapRemovedFromNetwork(Entity<MoonlightZMapComponent> ent, ref MoonlightMapRemovedFromZNetworkEvent args)
    {
        if (!TryComp<MapComponent>(ent, out var map))
            return;

        foreach (var grid in Map.GetAllGrids(map.MapId))
        {
            _planetaryGridMaps.Remove(grid.Owner);

            if (RestoreRuntimeGridRoof(grid.Owner) ||
                !HasComp<MoonlightZLevelRoofComponent>(grid.Owner) ||
                !TryComp<RoofComponent>(grid.Owner, out var roof) ||
                roof.Data.Count == 0)
            {
                continue;
            }

            roof.Data.Clear();
            Dirty(grid.Owner, roof);
        }
    }

    private void OnMapRoofGridStartup(Entity<MoonlightZLevelRoofComponent> ent, ref ComponentStartup args)
    {
        if (_recalculatingMapRoofs ||
            !TryComp<MapGridComponent>(ent, out _) ||
            !XformQuery.TryComp(ent, out var xform) ||
            xform.MapUid is not { } mapUid ||
            !ZLevel.TryGetMapNetwork(mapUid, out var network))
        {
            return;
        }

        // GridStartup already registered the fragment's roof columns before it inherited the marker.
        if (_planetaryGridMaps.TryGetValue(ent.Owner, out var attached) &&
            attached == mapUid &&
            RemComp<MoonlightPlanetaryGridRoofComponent>(ent.Owner))
        {
            _planetaryLighting.ConfigureGridShadow(ent.Owner, mapUid);
            return;
        }

        RecalculateMapRoofs(network);
        _planetaryLighting.TrySynchronizePlanetaryLighting(network);
    }

    private void OnMapGridStartup(GridStartupEvent args)
    {
        if (_recalculatingMapRoofs ||
            !GridQuery.TryComp(args.EntityUid, out var grid) ||
            !XformQuery.TryComp(args.EntityUid, out var xform) ||
            xform.MapUid is not { } mapUid)
        {
            return;
        }

        TryAttachGridToPlanet((args.EntityUid, grid), mapUid, xform);
    }

    private void OnMapGridMoved(ref MoveEvent args)
    {
        var uid = args.Sender;
        if (args.Component.GridUid != uid || _recalculatingMapRoofs ||
            !GridQuery.TryComp(uid, out var mapGrid) || !mapGrid.Running || TerminatingOrDeleted(uid))
        {
            return;
        }

        var grid = new Entity<MapGridComponent>(uid, mapGrid);
        var newMap = args.Component.MapUid;
        var wasEnrolled = _planetaryGridMaps.TryGetValue(grid.Owner, out var oldMap);
        if (wasEnrolled && newMap != oldMap)
        {
            _planetaryGridMaps.Remove(grid.Owner);
            if (!RestoreRuntimeGridRoof(grid.Owner) && TryComp<RoofComponent>(grid.Owner, out var roof))
            {
                roof.Data.Clear();
                Dirty(grid.Owner, roof);
            }
        }

        if (wasEnrolled && ZLevel.TryGetMapNetwork(oldMap, out var oldNetwork))
        {
            // Grid transforms are relative to their map. Recheck the old footprint as well as the
            // new one so moving an upper grid clears the cover it previously cast below.
            var oldMatrix = Matrix3Helpers.CreateTransform(args.OldPosition.Position, args.OldRotation);
            var currentMatrix = newMap == oldMap ? Xform.GetWorldMatrix(args.Component) : (Matrix3x2?) null;
            UpdateGridRoofColumns(oldNetwork.Comp, grid, oldMatrix, currentMatrix);
        }

        if (args.ParentChanged && newMap is { } mapUid && (!wasEnrolled || mapUid != oldMap))
            TryAttachGridToPlanet(grid, mapUid, args.Component);
    }

    private void TryAttachGridToPlanet(Entity<MapGridComponent> grid, EntityUid mapUid, TransformComponent xform)
    {
        if (_planetaryGridMaps.ContainsKey(grid.Owner) ||
            !ZLevel.TryGetMapNetwork(mapUid, out var network) ||
            !_planetaryLighting.IsPlanetaryNetwork(network.Comp))
        {
            return;
        }

        _planetaryGridMaps.Add(grid.Owner, mapUid);
        var hasZLevelRoof = HasComp<MoonlightZLevelRoofComponent>(grid.Owner);
        if (!hasZLevelRoof)
        {
            TryComp<ImplicitRoofComponent>(grid.Owner, out var implicitRoof);
            TryComp<RoofComponent>(grid.Owner, out var previousRoof);
            AddComp(grid.Owner, new MoonlightPlanetaryGridRoofComponent
            {
                PreviousImplicitColor = implicitRoof?.Color,
                PreviousRoofColor = previousRoof?.Color,
                PreviousRoofData = previousRoof?.Data,
            });
            RemComp<RoofComponent>(grid.Owner);
        }

        EnsureComp<RoofComponent>(grid.Owner);
        if (TryComp<MoonlightZLevelRoofAmbientComponent>(mapUid, out var ambient))
            SetGridRoofAmbient(grid.Owner, ambient.Color);

        RemComp<ImplicitRoofComponent>(grid.Owner);

        UpdateGridRoofColumns(network.Comp, grid, Xform.GetWorldMatrix(xform));
        if (hasZLevelRoof)
            _planetaryLighting.ConfigureGridShadow(grid.Owner, mapUid);
    }

    private bool RestoreRuntimeGridRoof(EntityUid gridUid)
    {
        if (!TryComp<MoonlightPlanetaryGridRoofComponent>(gridUid, out var previous))
            return false;

        if (TerminatingOrDeleted(gridUid))
            return true;

        RemComp<MoonlightPlanetaryGridRoofComponent>(gridUid);
        RemComp<RoofComponent>(gridUid);
        if (previous.PreviousRoofColor is { } roofColor && previous.PreviousRoofData is { } roofData)
            AddComp(gridUid, new RoofComponent { Color = roofColor, Data = roofData });

        if (previous.PreviousImplicitColor is { } color)
            AddComp(gridUid, new ImplicitRoofComponent { Color = color });

        return true;
    }

    private void UpdateGridRoofColumns(
        MoonlightZMapNetworkComponent network,
        Entity<MapGridComponent> grid,
        Matrix3x2 matrix,
        Matrix3x2? secondMatrix = null)
    {
        _movedGridColumns.Clear();
        foreach (var tile in Map.GetAllTiles(grid.Owner, grid.Comp))
        {
            var local = Map.TileCenterToVector(grid, tile.GridIndices);
            _movedGridColumns.Add(Vector2.Transform(local, matrix).Floored());
            if (secondMatrix is { } other)
                _movedGridColumns.Add(Vector2.Transform(local, other).Floored());
        }

        UpdateMapRoofColumns(network, _movedGridColumns);
    }

    private void OnMapGridRemoved(GridRemovalEvent args)
    {
        RestoreRuntimeGridRoof(args.EntityUid);

        if (_recalculatingMapRoofs)
        {
            _planetaryGridMaps.Remove(args.EntityUid);
            return;
        }

        EntityUid mapUid;
        if (!_planetaryGridMaps.Remove(args.EntityUid, out mapUid))
        {
            if (!HasComp<MoonlightZLevelRoofComponent>(args.EntityUid) ||
                !XformQuery.TryComp(args.EntityUid, out var xform) ||
                xform.MapUid is not { } currentMapUid)
            {
                return;
            }

            mapUid = currentMapUid;
        }

        if (TerminatingOrDeleted(mapUid) ||
            !ZLevel.TryGetMapNetwork(mapUid, out var network) ||
            TerminatingOrDeleted(network.Owner))
        {
            return;
        }

        RecalculateMapRoofs(network);
    }

    public void SetMapRoofAmbient(EntityUid mapUid, Color color)
    {
        var ambient = EnsureComp<MoonlightZLevelRoofAmbientComponent>(mapUid);
        ambient.Color = color;

        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        foreach (var grid in Map.GetAllGrids(map.MapId))
        {
            if (!HasMapRoofGrid(grid.Owner))
                continue;

            SetGridRoofAmbient(grid.Owner, color);
        }
    }

    private void RecalculateMapRoofs(Entity<MoonlightZMapNetworkComponent> network)
    {
        _roofMap.Clear();
        _recalculatingMapRoofs = true;

        try
        {
            _planetaryLighting.EnrollExistingPlanetaryGrids(network);

            var maps = network.Comp.SortedZLevels;
            for (var i = maps.Count - 1; i >= 0; i--)
            {
                var map = maps[i];
                if (!TryComp<MapComponent>(map, out var mapComponent))
                    continue;

                _opaqueOnMapLevel.Clear();
                var upperProceduralGridCount = _proceduralRoofGrids.Count;

                foreach (var grid in Map.GetAllGrids(mapComponent.MapId))
                {
                    var gridUid = grid.Owner;
                    if (!HasMapRoofGrid(gridUid) || TerminatingOrDeleted(gridUid))
                        continue;

                    _planetaryGridMaps[gridUid] = map;
                    var roofComp = EnsureComp<RoofComponent>(gridUid);
                    if (TryComp<MoonlightZLevelRoofAmbientComponent>(map, out var ambient) &&
                        roofComp.Color != ambient.Color)
                    {
                        roofComp.Color = ambient.Color;
                        Dirty(gridUid, roofComp);
                    }

                    RemCompDeferred<ImplicitRoofComponent>(gridUid);

                    if (roofComp.Data.Count != 0)
                    {
                        roofComp.Data.Clear();
                        Dirty(gridUid, roofComp);
                    }

                    var gridToWorld = Xform.GetWorldMatrix(gridUid);
                    if (_biomeQuery.TryComp(gridUid, out var biome) && biome.Enabled)
                        _proceduralRoofGrids.Add((grid, Xform.GetInvWorldMatrix(gridUid)));

                    foreach (var tileRef in Map.GetAllTiles(gridUid, grid.Comp))
                    {
                        var localCenter = Map.TileCenterToVector(grid, tileRef.GridIndices);
                        var worldTile = Vector2.Transform(localCenter, gridToWorld).Floored();
                        var covered = _roofMap.Contains(worldTile);
                        if (!covered && HasUnloadedRoofAbove(worldTile, upperProceduralGridCount))
                        {
                            covered = true;
                            _roofMap.Add(worldTile);
                        }

                        Roof.SetRoof((gridUid, grid.Comp, roofComp), tileRef.GridIndices, covered);
                        if (BlocksSunlight(tileRef.Tile))
                            _opaqueOnMapLevel.Add(worldTile);
                    }
                }

                _roofMap.UnionWith(_opaqueOnMapLevel);
            }
        }
        finally
        {
            _proceduralRoofGrids.Clear();
            _recalculatingMapRoofs = false;
        }
    }

    private bool HasUnloadedRoofAbove(Vector2i worldTile, int upperGridCount)
    {
        var worldCenter = (Vector2) worldTile + new Vector2(0.5f);
        for (var i = 0; i < upperGridCount; i++)
        {
            var (grid, worldToGrid) = _proceduralRoofGrids[i];
            var tile = (Vector2.Transform(worldCenter, worldToGrid) / grid.Comp.TileSize).Floored();
            if (Map.TryGetTileRef(grid, grid.Comp, tile, out var tileRef) && !tileRef.Tile.IsEmpty)
                continue;

            if (UnloadedTileBlocksSunlight(grid, tile))
                return true;
        }

        return false;
    }

    private void SetGridRoofAmbient(EntityUid gridUid, Color color)
    {
        var roof = EnsureComp<RoofComponent>(gridUid);
        if (roof.Color == color)
            return;

        roof.Color = color;
        Dirty(gridUid, roof);
    }
}
