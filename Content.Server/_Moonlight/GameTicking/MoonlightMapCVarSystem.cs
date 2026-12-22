using Content.Server._Moonlight.Planet;
using Content.Shared._Moonlight.CCVar;
using Content.Shared.CCVar;
using Content.Shared.Maps;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._Moonlight.GameTicking;

/// <summary>
/// Sets the server defaults for the main map of a round. Explicit server configuration takes precedence.
/// </summary>
public sealed partial class MoonlightMapCVarSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IServerNetManager _net = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IGameTiming _timing = default!;

    public void ApplyMapDefaults(GameMapPrototype map)
    {
        var colony = IsColony(map);
        _configuration.OverrideDefault(MoonlightCCVars.AtmosEnabled, !colony);
        _configuration.OverrideDefault(MoonlightCCVars.DisableShuttleEvents, colony);
        ApplyConstructionDefault(colony);
        _configuration.OverrideDefault(CCVars.ArrivalsShuttles, !colony);

        Log.Info($"Round map {map.ID}: {Describe(MoonlightCCVars.AtmosEnabled)}, " +
                 $"{Describe(MoonlightCCVars.DisableShuttleEvents)}, " +
                 $"{Describe(MoonlightCCVars.RestrictPlanetGridConstruction)}, " +
                 $"{Describe(CCVars.ArrivalsShuttles)}");

        string Describe(CVarDef<bool> flag) => $"{flag.Name}={_configuration.GetCVar(flag)}";
    }

    private void ApplyConstructionDefault(bool colony)
    {
        var flag = MoonlightCCVars.RestrictPlanetGridConstruction;
        var previous = _configuration.GetCVar(flag);
        _configuration.OverrideDefault(flag, colony);
        var current = _configuration.GetCVar(flag);
        if (previous == current)
            return;

        // OverrideDefault skips connected clients. SetCVar would override future map defaults.
        _net.ServerSendToAll(new MsgConVars
        {
            Tick = _timing.CurTick,
            NetworkedVars = [(flag.Name, current)],
        });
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
