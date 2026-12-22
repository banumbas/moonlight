/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Server._Moonlight.ZLevels.Core;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Serialization.Manager;

namespace Content.Server._Moonlight.Planet;

/// <summary>
/// Keeps planetary maps and terrain grids on the day/night cycle of their reference Z-level.
/// </summary>
public sealed partial class MoonlightPlanetaryLightingSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private MoonlightZLevelsSystem _zLevels = default!;
    [Dependency] private ISerializationManager _serialization = default!;

    private static readonly Color PlanetaryLightColor = Color.FromHex("#D8B059");
    private readonly HashSet<EntityUid> _synchronizingNetworks = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MoonlightZMapComponent, LightCycleOffsetEvent>(
            OnPlanetaryLightCycleOffset,
            after: [typeof(Content.Server.Light.EntitySystems.SunShadowSystem)]);
    }

    private void OnPlanetaryLightCycleOffset(Entity<MoonlightZMapComponent> ent, ref LightCycleOffsetEvent args)
    {
        if (!_zLevels.TryGetMapNetwork(ent, out var network) ||
            _synchronizingNetworks.Contains(network.Owner) ||
            !IsPlanetaryNetwork(network.Comp) ||
            !TryGetReferenceMap(network.Comp, out var referenceMap))
            return;

        // A late MapInit can roll a new offset. Only the reference map sets the time.
        if (ent.Owner != referenceMap)
        {
            TrySynchronizePlanetaryLighting(network);
            return;
        }

        foreach (var mapUid in network.Comp.SortedZLevels)
        {
            if (!mapUid.IsValid())
                continue;

            if (mapUid != referenceMap)
                SetLightOffset(mapUid, args.Offset);
            else if (TryComp<LightCycleComponent>(mapUid, out var cycle))
                cycle.InitialOffset = false;

            if (!TryComp<MapComponent>(mapUid, out var map))
                continue;

            foreach (var grid in _map.GetAllGrids(map.MapId))
            {
                if (grid.Owner != mapUid && HasComp<MoonlightZLevelRoofComponent>(grid.Owner))
                    SetShadowOffset(grid.Owner, args.Offset);
            }
        }
    }

    internal bool TrySynchronizePlanetaryLighting(Entity<MoonlightZMapNetworkComponent> network)
    {
        if (!IsPlanetaryNetwork(network.Comp) ||
            !TryGetReferenceMap(network.Comp, out var referenceMap))
        {
            return false;
        }

        // Adding a cycle to an initialized map can raise LightCycleOffsetEvent here.
        if (!_synchronizingNetworks.Add(network.Owner))
            return true;

        try
        {
            var (cycle, shadows) = ConfigureReferenceMap(referenceMap);
            foreach (var mapUid in network.Comp.SortedZLevels)
            {
                if (!mapUid.IsValid())
                    continue;

                if (mapUid != referenceMap)
                    ConfigurePlanetaryMap(mapUid, cycle, shadows);

                ConfigureGridLighting(mapUid, shadows);
            }

            return true;
        }
        finally
        {
            _synchronizingNetworks.Remove(network.Owner);
        }
    }

    private (LightCycleComponent Cycle, SunShadowCycleComponent Shadows) ConfigureReferenceMap(EntityUid mapUid)
    {
        TryComp<MapLightComponent>(mapUid, out var existingLight);
        TryComp<LightCycleComponent>(mapUid, out var existingCycle);
        var color = GetPlanetaryLightColor(existingLight, existingCycle);

        // LightCycle reads MapLight immediately if the map has already initialized.
        var light = EnsureComp<MapLightComponent>(mapUid);
        light.AmbientLightColor = color;
        Dirty(mapUid, light);

        var cycle = EnsureComp<LightCycleComponent>(mapUid);
        cycle.OriginalColor = color;
        cycle.InitialOffset = false;
        Dirty(mapUid, cycle);

        EnsureComp<SunShadowComponent>(mapUid);
        var shadows = EnsureComp<SunShadowCycleComponent>(mapUid);
        shadows.Duration = cycle.Duration;
        shadows.Offset = cycle.Offset;
        Dirty(mapUid, shadows);
        return (cycle, shadows);
    }

    private void ConfigureGridLighting(EntityUid mapUid, SunShadowCycleComponent shadows)
    {
        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        foreach (var grid in _map.GetAllGrids(map.MapId))
        {
            if (!HasComp<MoonlightZLevelRoofComponent>(grid.Owner))
                continue;

            EnsureComp<RoofComponent>(grid.Owner);
            RemCompDeferred<ImplicitRoofComponent>(grid.Owner);
            if (grid.Owner != mapUid)
                ConfigureShadowCycle(grid.Owner, shadows);
        }
    }

    private void ConfigurePlanetaryMap(
        EntityUid mapUid,
        LightCycleComponent referenceCycle,
        SunShadowCycleComponent referenceShadowCycle)
    {
        var mapLight = EnsureComp<MapLightComponent>(mapUid);
        mapLight.AmbientLightColor = referenceCycle.OriginalColor;
        Dirty(mapUid, mapLight);

        var cycle = EnsureComp<LightCycleComponent>(mapUid);
        // Keep each map's own replication setting.
        var netSync = cycle.NetSyncEnabled;
        _serialization.CopyTo(referenceCycle, ref cycle, notNullableOverride: true);
        cycle.NetSyncEnabled = netSync;
        Dirty(mapUid, cycle);

        ConfigureShadowCycle(mapUid, referenceShadowCycle);
    }

    internal void ConfigureMapInNetwork(EntityUid mapUid, Entity<MoonlightZMapNetworkComponent> network)
    {
        if (!IsPlanetaryNetwork(network.Comp))
            return;

        EnrollMapGrids(mapUid);
        TrySynchronizePlanetaryLighting(network);
    }

    private void EnrollMapGrids(EntityUid mapUid)
    {
        if (!TryComp<MapComponent>(mapUid, out var map))
            return;

        foreach (var grid in _map.GetAllGrids(map.MapId))
        {
            if (!HasComp<MoonlightPlanetaryGridRoofComponent>(grid.Owner) && !TerminatingOrDeleted(grid.Owner))
                EnsureComp<MoonlightZLevelRoofComponent>(grid.Owner);
        }
    }

    internal void EnrollExistingPlanetaryGrids(Entity<MoonlightZMapNetworkComponent> network)
    {
        if (!IsPlanetaryNetwork(network.Comp))
            return;

        foreach (var mapUid in network.Comp.SortedZLevels)
        {
            if (mapUid.IsValid())
                EnrollMapGrids(mapUid);
        }
    }

    internal bool IsPlanetaryNetwork(MoonlightZMapNetworkComponent network)
    {
        foreach (var mapUid in network.SortedZLevels)
        {
            if (!mapUid.IsValid())
                continue;

            if (HasComp<MoonlightZLevelRoofComponent>(mapUid))
                return true;

            if (HasComp<LightCycleComponent>(mapUid) && HasComp<SunShadowComponent>(mapUid))
                return true;

            if (!TryComp<MapComponent>(mapUid, out var map))
                continue;

            foreach (var grid in _map.GetAllGrids(map.MapId))
            {
                if (HasComp<MoonlightZLevelRoofComponent>(grid.Owner))
                    return true;
            }
        }

        return false;
    }

    private static bool TryGetReferenceMap(MoonlightZMapNetworkComponent network, out EntityUid mapUid)
    {
        if (network.ZLevels.TryGetValue(0, out var levelZero) && levelZero is { } validLevelZero)
        {
            mapUid = validLevelZero;
            return true;
        }

        for (var i = network.SortedZLevels.Count - 1; i >= 0; i--)
        {
            var candidate = network.SortedZLevels[i];
            if (!candidate.IsValid())
                continue;

            mapUid = candidate;
            return true;
        }

        mapUid = EntityUid.Invalid;
        return false;
    }

    private static Color GetPlanetaryLightColor(MapLightComponent? mapLight, LightCycleComponent? cycle)
    {
        if (cycle is not null && cycle.OriginalColor != Color.Transparent)
            return cycle.OriginalColor;

        return mapLight is not null && mapLight.AmbientLightColor != MapLightComponent.DefaultColor
            ? mapLight.AmbientLightColor
            : PlanetaryLightColor;
    }

    private void ConfigureShadowCycle(EntityUid uid, SunShadowCycleComponent source)
    {
        EnsureComp<SunShadowComponent>(uid);
        var target = EnsureComp<SunShadowCycleComponent>(uid);
        target.Duration = source.Duration;
        target.Offset = source.Offset;
        target.Directions.Clear();
        target.Directions.AddRange(source.Directions);
        Dirty(uid, target);
    }

    internal void ConfigureGridShadow(EntityUid gridUid, EntityUid mapUid)
    {
        if (gridUid != mapUid && TryComp<SunShadowCycleComponent>(mapUid, out var cycle))
            ConfigureShadowCycle(gridUid, cycle);
    }

    private void SetLightOffset(EntityUid mapUid, TimeSpan offset)
    {
        if (TryComp<LightCycleComponent>(mapUid, out var cycle))
        {
            cycle.Offset = offset;
            cycle.InitialOffset = false;
            Dirty(mapUid, cycle);
        }

        SetShadowOffset(mapUid, offset);
    }

    private void SetShadowOffset(EntityUid uid, TimeSpan offset)
    {
        if (!TryComp<SunShadowCycleComponent>(uid, out var shadowCycle))
            return;

        shadowCycle.Offset = offset;
        Dirty(uid, shadowCycle);
    }
}
