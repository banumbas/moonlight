using System.Numerics;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Destructible;
using Content.Shared.FixedPoint;
using Content.Shared.Maps;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._Moonlight.ZCollapse;

public sealed partial class MoonlightZCollapseSystem
{
    // Each unsupported layer has its own deadline, even on a tile with multiple floor layers.
    [Dependency] private TileSystem _tile = default!;
    [Dependency] private SharedDestructibleSystem _destructible = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private EntityQuery<DamageableComponent> _damageableQuery = default!;

    private const int MaxCollapsesPerTick = 8;
    private const float CollapseDelayMinSeconds = 3f;
    private const float CollapseDelayMaxSeconds = 10f;
    private const float DropImpulseMin = 0f;
    private const float DropImpulseMax = 1.5f;

    // Trigger normal destruction thresholds, including debris and refunds.
    private static readonly DamageSpecifier CollapseDamage = new()
    {
        DamageDict =
        {
            ["Blunt"] = FixedPoint2.New(1000),
            ["Structural"] = FixedPoint2.New(1000),
        },
    };

    private static readonly EntProtoId CollapseDustEffect = "MoonlightDustEffect";
    private static readonly SoundSpecifier CollapseSound = new SoundPathSpecifier("/Audio/Magic/rumble.ogg");

    private readonly List<EntityUid> _gridsWithTimers = new();
    private readonly List<Vector2i> _dueTiles = new(MaxCollapsesPerTick);

    private void ScheduleCollapsingTiles(Entity<MapGridComponent> grid, MoonlightGridStabilityComponent comp)
    {
        if (!_map.IsInitialized(Transform(grid).MapUid))
            return;

        if (IsFoundationGrid(grid))
        {
            comp.PendingCollapses.Clear();
            return;
        }

        foreach (var tile in comp.ConstructedTiles)
        {
            if (comp.Stability.ContainsKey(tile))
            {
                comp.UnsupportedMapTiles.Remove(tile);
                comp.PendingCollapses.Remove(tile);
                continue;
            }

            // Recalculation must preserve the original deadline.
            if (comp.UnsupportedMapTiles.Contains(tile) || comp.PendingCollapses.ContainsKey(tile))
                continue;

            if (!_map.TryGetTile(grid.Comp, tile, out var current) || current.IsEmpty || IsPermanentTile(current))
                continue;

            PlayCollapseEffects(grid, tile);
            var now = _timing.CurTime;
            var delay = _random.NextFloat(CollapseDelayMinSeconds, CollapseDelayMaxSeconds);
            comp.PendingCollapses[tile] = now + TimeSpan.FromSeconds(delay);
        }
    }

    private void ProcessPendingCollapses()
    {
        // A split can add stability components, so finish the query before removing tiles.
        _gridsWithTimers.Clear();
        var query = AllEntityQuery<MoonlightGridStabilityComponent>();
        while (query.MoveNext(out var uid, out var stability))
        {
            if (stability.PendingCollapses.Count > 0)
                _gridsWithTimers.Add(uid);
        }

        var budget = MaxCollapsesPerTick;
        foreach (var gridUid in _gridsWithTimers)
        {
            if (!_stabilityQuery.TryComp(gridUid, out var comp) || !_gridQuery.TryComp(gridUid, out var grid) ||
                TerminatingOrDeleted(gridUid))
                continue;

            var column = GetColumnId(gridUid);
            if (_inFlightJobs.ContainsKey(column) || _dirtyColumns.Contains(column))
                continue;

            _dueTiles.Clear();
            foreach (var (tile, collapseAt) in comp.PendingCollapses)
            {
                if (collapseAt > _timing.CurTime)
                    continue;

                _dueTiles.Add(tile);
                if (_dueTiles.Count >= budget)
                    break;
            }

            foreach (var tile in _dueTiles)
            {
                // A split invalidates the support indices on both the original and the fragment.
                if (_pendingIndexScan.Contains(gridUid) || TerminatingOrDeleted(gridUid))
                    break;

                if (!comp.PendingCollapses.Remove(tile))
                    continue;

                CollapseTile((gridUid, grid), tile);
                if (--budget == 0)
                    return;
            }
        }
    }

    private void CollapseTile(Entity<MapGridComponent> grid, Vector2i tile)
    {
        if (!_map.TryGetTileRef(grid, grid.Comp, tile, out var tileRef) || !IsConstructedTile(tileRef.Tile))
            return;

        var tileDef = (ContentTileDefinition)_tileDefMan[tileRef.Tile.TypeId];
        _tileHistoryQuery.TryComp(grid, out var history);
        if (tileDef.Indestructible || HasNaturalUnderlay(history, tile))
            return;

        // An old save may reference a missing layer. Check it before destroying fixtures or dropping items.
        var layers = GetTileLayers(history, tile);
        if (layers != null && tileDef.BaseTurf == null)
            return;

        var previous = layers != null ? layers[^1] : tileDef.BaseTurf;
        if (previous is { } id && (string.IsNullOrEmpty(id.Id) || !_tileDefMan.TryGetDefinition(id, out _)))
            return;

        PlayCollapseEffects(grid, tile);
        DestroyAnchoredEntities(grid, tile);
        DropTileItemBelow(grid, tile, tileDef);

        if (previous == null)
            _map.SetTile(grid, tile, Tile.Empty);
        else
            _tile.DeconstructTile(tileRef, spawnItem: false, removeDecals: false);
    }

    private void PlayCollapseEffects(Entity<MapGridComponent> grid, Vector2i tile)
    {
        var coords = _map.GridTileToLocal(grid, grid.Comp, tile);
        SpawnAtPosition(CollapseDustEffect, coords);
        _audio.PlayPvs(CollapseSound, coords);
    }

    private void DropTileItemBelow(Entity<MapGridComponent> grid, Vector2i tile, ContentTileDefinition tileDef)
    {
        var itemProto = tileDef.ItemDropPrototypeName;
        if (itemProto == null)
            return;

        if (!TryGetOwningMap(grid, out var mapUid) ||
            !_zMapQuery.TryGetComponent(mapUid, out var zMap) ||
            !_zLevel.TryMapDown((mapUid, zMap), out var belowMap))
        {
            return;
        }

        var world = _map.GridTileToWorldPos(grid, grid.Comp, tile);
        var local = Vector2.Transform(world, _transform.GetInvWorldMatrix(belowMap.Owner));
        var item = SpawnAtPosition(itemProto, new EntityCoordinates(belowMap.Owner, local));
        _zLevel.SetZPosition(item, 0.9f);

        _transform.SetLocalRotation(item, _random.NextAngle());
        if (TryComp<PhysicsComponent>(item, out var physics))
            _physics.ApplyLinearImpulse(item, _random.NextVector2(DropImpulseMin, DropImpulseMax), body: physics);
    }

    private void DestroyAnchoredEntities(Entity<MapGridComponent> grid, Vector2i tile)
    {
        // Destruction may detach other entities on this tile.
        var anchored = new List<EntityUid>();
        _map.GetAnchoredEntities(grid, tile, anchored);
        foreach (var uid in anchored)
        {
            if (_damageableQuery.TryGetComponent(uid, out var damageable))
            {
                _damageable.TryChangeDamage((uid, damageable),
                    CollapseDamage,
                    ignoreResistances: true,
                    ignoreGlobalModifiers: true);
            }

            _destructible.DestroyEntity(uid);
        }
    }
}
