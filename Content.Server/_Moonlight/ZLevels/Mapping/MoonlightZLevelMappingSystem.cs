/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Server._Moonlight.ZLevels.Core;
using Content.Server._Moonlight.ZLevels.Lighting;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Robust.Shared.Map;

namespace Content.Server._Moonlight.ZLevels.Mapping;

public sealed partial class MoonlightZLevelMappingSystem : EntitySystem
{
    [Dependency] private MoonlightZLevelsSystem _zLevels = default!;
    [Dependency] private MoonlightPlanetaryLightingSystem _lighting = default!;
    [Dependency] private SharedMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MoonlightZMapComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MoonlightZMapComponent, MoonlightMapAddedIntoZNetworkEvent>(OnAddedIntoZNetwork);
    }

    private void OnAddedIntoZNetwork(Entity<MoonlightZMapComponent> ent, ref MoonlightMapAddedIntoZNetworkEvent args)
    {
        if (_map.IsInitialized(ent))
        {
            EntityManager.AddComponents(ent, args.Network.Comp.Components);
            _lighting.ConfigureMapInNetwork(ent.Owner, args.Network);
        }
        else
        {
            var hasInitializedMaps = false;
            foreach (var existingMapUid in args.Network.Comp.ZLevels.Values)
            {
                if (existingMapUid.HasValue && _map.IsInitialized(existingMapUid.Value))
                {
                    hasInitializedMaps = true;
                    break;
                }
            }

            if (hasInitializedMaps)
                _map.InitializeMap(ent.Owner);
        }
    }

    private void OnMapInit(Entity<MoonlightZMapComponent> ent, ref MapInitEvent args)
    {
        if (!_zLevels.TryGetMapNetwork(ent, out var network))
            return;

        EntityManager.AddComponents(ent, network.Comp.Components);
        _lighting.ConfigureMapInNetwork(ent.Owner, network);
    }
}
