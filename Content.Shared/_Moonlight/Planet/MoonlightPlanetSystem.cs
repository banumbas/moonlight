using Content.Shared._Moonlight.CCVar;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Shared._Moonlight.Planet;

/// <summary>Identifies planetary levels and applies their shared construction rules.</summary>
public sealed partial class MoonlightPlanetSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private EntityQuery<MoonlightPlanetMapComponent> _planetQuery = default!;
    [Dependency] private EntityQuery<MoonlightZMapComponent> _zMapQuery = default!;
    [Dependency] private EntityQuery<MoonlightZMapNetworkComponent> _networkQuery = default!;
    [Dependency] private EntityQuery<TransformComponent> _transformQuery = default!;

    public bool CanStartNewGrid(EntityUid? map)
    {
        return !_configuration.GetCVar(MoonlightCCVars.RestrictPlanetGridConstruction) ||
               !IsPlanetMap(map);
    }

    public bool CanPlaceTile(Entity<MapGridComponent> grid, Vector2i tile)
    {
        if (CanStartNewGrid(_transformQuery.Comp(grid.Owner).MapUid))
            return true;

        return HasTile(tile) ||
               HasTile(tile + new Vector2i(1, 0)) ||
               HasTile(tile + new Vector2i(-1, 0)) ||
               HasTile(tile + new Vector2i(0, 1)) ||
               HasTile(tile + new Vector2i(0, -1));

        bool HasTile(Vector2i indices) =>
            _map.TryGetTile(grid.Comp, indices, out var existing) && !existing.IsEmpty;
    }

    public bool IsPlanetMap(EntityUid? map)
    {
        if (_planetQuery.HasComp(map))
            return true;

        // Empty sky and underground layers can belong to a planet without a terrain biome.
        if (!_zMapQuery.TryComp(map, out var zMap) || !_networkQuery.TryComp(zMap.NetworkUid, out var network))
            return false;

        foreach (var level in network.SortedZLevels)
        {
            if (_planetQuery.HasComp(level))
                return true;
        }

        return false;
    }
}
