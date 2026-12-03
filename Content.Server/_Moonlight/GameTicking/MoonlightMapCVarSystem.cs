using Content.Server._Moonlight.Station;
using Content.Shared._Moonlight.CCVar;
using Content.Shared.CCVar;
using Content.Shared.Maps;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Server._Moonlight.GameTicking;

/// <summary>
/// Sets the server defaults for the main map of a round. Explicit server configuration takes precedence.
/// </summary>
public sealed partial class MoonlightMapCVarSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    public void ApplyMapDefaults(GameMapPrototype map)
    {
        var colony = IsColony(map);
        _configuration.OverrideDefault(MoonlightCCVars.AtmosEnabled, !colony);
        _configuration.OverrideDefault(MoonlightCCVars.DisableShuttleEvents, colony);
        _configuration.OverrideDefault(CCVars.ArrivalsShuttles, !colony);

        Log.Info($"Round map {map.ID}: {MoonlightCCVars.AtmosEnabled.Name}={_configuration.GetCVar(MoonlightCCVars.AtmosEnabled)}, " +
                 $"{MoonlightCCVars.DisableShuttleEvents.Name}={_configuration.GetCVar(MoonlightCCVars.DisableShuttleEvents)}, " +
                 $"{CCVars.ArrivalsShuttles.Name}={_configuration.GetCVar(CCVars.ArrivalsShuttles)}");
    }

    private bool IsColony(GameMapPrototype map)
    {
        var factory = EntityManager.ComponentFactory;
        foreach (var station in map.Stations.Values)
        {
            if (station.StationComponentOverrides.TryGetComponent<MoonlightStationBiomeComponent>(factory, out _))
                return true;

            if (_prototypes.TryIndex(station.StationPrototype, out var prototype) &&
                prototype.TryComp<MoonlightStationBiomeComponent>(out _, factory))
                return true;
        }

        return false;
    }
}
