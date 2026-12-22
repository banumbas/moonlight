/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server._Moonlight.Planet;
using Content.Server._Moonlight.ZLevels.Core.Components;
using Content.Server.Station.Events;
using Content.Server.Station.Systems;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.Gravity;
using JetBrains.Annotations;
using Robust.Server.GameObjects;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map.Components;
using Robust.Shared.Utility;

namespace Content.Server._Moonlight.ZLevels.Core;

public sealed partial class MoonlightZLevelsSystem : MoonlightSharedZLevelsSystem
{
    [Dependency] private MapSystem _map = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private StationSystem _station = default!;

    [Dependency] private EntityQuery<MapGridComponent> _mapGridQuery = default!;

    public override void Initialize()
    {
        base.Initialize();

        InitView();

        SubscribeLocalEvent<MoonlightStationZLevelsComponent, StationPostInitEvent>(OnStationPostInit);
        SubscribeLocalEvent<MoonlightStationZLevelsComponent, EntityTerminatingEvent>(OnStationTerminating);
        SubscribeLocalEvent<MoonlightZMapComponent, EntityTerminatingEvent>(OnZMapTerminating);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        ShutdownView();
    }

    private void OnStationTerminating(Entity<MoonlightStationZLevelsComponent> ent, ref EntityTerminatingEvent args)
    {
        if (ent.Comp.ZNetworkEntity is { } netUid && Exists(netUid))
        {
            QueueDel(netUid);
        }
    }

    private void OnZMapTerminating(Entity<MoonlightZMapComponent> ent, ref EntityTerminatingEvent args)
    {
        var netUid = ent.Comp.NetworkUid;
        ent.Comp.MapAbove = null;
        ent.Comp.MapBelow = null;
        ent.Comp.NetworkUid = EntityUid.Invalid;

        if (netUid != EntityUid.Invalid && TryComp<MoonlightZMapNetworkComponent>(netUid, out var netComp))
        {
            RemoveMapFromNetwork((netUid, netComp), ent.Owner);
        }
    }

    private void OnStationPostInit(Entity<MoonlightStationZLevelsComponent> ent, ref StationPostInitEvent args)
    {
        if (ent.Comp.MapsAbove.Count == 0 && ent.Comp.MapsBelow.Count == 0)
            return;

        var stationName = MetaData(ent).EntityName;
        var stationNetwork = CreateMapNetwork(ent.Comp.ZLevelsComponentOverrides);
        ent.Comp.ZNetworkEntity = stationNetwork;
        _meta.SetEntityName(stationNetwork, $"Station z-Network: {stationName}");

        var mainGrid = _station.GetLargestGrid(ent.Owner)
            ?? throw new Exception("Station has no grids to base z-levels off of!");
        var mainMap = Transform(mainGrid).MapUid
            ?? throw new Exception("Station main grid has no parent map entity!");

        TryComp<GravityComponent>(mainMap, out var baseGravity);
        var planetary = HasComp<MoonlightStationBiomeComponent>(ent);
        var mapDepths = new Dictionary<EntityUid, int> { [mainMap] = 0 };

        for (var i = 0; i < ent.Comp.MapsBelow.Count; i++)
            LoadLevel(ent.Comp.MapsBelow[i], i - ent.Comp.MapsBelow.Count);

        for (var i = 0; i < ent.Comp.MapsAbove.Count; i++)
            LoadLevel(ent.Comp.MapsAbove[i], i + 1);

        TryAddMapsIntoNetwork(stationNetwork, mapDepths);

        void LoadLevel(ResPath path, int depth)
        {
            if (!_mapLoader.TryLoadMap(path, out var map, out var grids))
            {
                Log.Error($"Failed to load station map {path} at depth {depth}.");
                return;
            }

            var level = map.Value;
            _map.InitializeMap(level.Comp.MapId);
            if (baseGravity != null)
            {
                var gravity = EnsureComp<GravityComponent>(level.Owner);
                gravity.Enabled = baseGravity.Enabled;
                Dirty(level.Owner, gravity);
            }

            _meta.SetEntityName(level.Owner, $"{stationName} [{depth}]");
            mapDepths.Add(level.Owner, depth);

            foreach (var grid in grids)
            {
                // Non-planetary maps can contain independent ships.
                if (!planetary && grid.Owner != level.Owner)
                    continue;

                // Underground exploration must not increase the station's tile count.
                if (depth < 0)
                    _station.AddAuxiliaryGridToStation(ent, grid.Owner);
                else
                    _station.AddGridToStation(ent, grid.Owner, grid.Comp);
            }
        }
    }

    /// <summary>
    /// Initializes all uninitialized maps in the z-network.
    /// </summary>
    [PublicAPI]
    public void InitializeZNetwork(Entity<MoonlightZMapNetworkComponent> network)
    {
        foreach (var (_, mapUid) in network.Comp.ZLevels)
        {
            if (!TryComp<MapComponent>(mapUid, out var mapComp))
            {
                Log.Error($"Map entity {mapUid} does not have MapComponent.");
                continue;
            }

            if (!_map.MapExists(mapComp.MapId))
            {
                Log.Error($"Map with ID {mapComp.MapId} does not exist.");
                continue;
            }

            if (_map.IsInitialized(mapComp.MapId))
            {
                Log.Debug($"Map with ID {mapComp.MapId} is already initialized.");
                continue;
            }

            _map.InitializeMap(mapComp.MapId);
            Log.Info($"Map with ID {mapComp.MapId} initialized.");
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        UpdateView(frameTime);
    }

    protected override bool HasUnloadedBiomeFloor(EntityUid mapUid, Vector2 worldPos)
    {
        return _planetaryBiomes.MoonlightHasUnloadedFloor(mapUid, worldPos);
    }
}
