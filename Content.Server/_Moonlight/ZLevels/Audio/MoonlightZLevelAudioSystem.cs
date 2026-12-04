using System.Numerics;
using Content.Server.Parallax;
using Content.Shared._Moonlight.Station.Components;
using Content.Shared._Moonlight.ZLevels.Audio;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Robust.Server.Audio;
using Robust.Server.GameStates;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Player;

namespace Content.Server._Moonlight.ZLevels.Audio;

public sealed partial class MoonlightZLevelAudioSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private BiomeSystem _biomes = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private MoonlightSharedZLevelsSystem _zLevels = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private EntityQuery<AudioComponent> _audioQuery = default!;
    [Dependency] private EntityQuery<MoonlightPlanetMapComponent> _planetMapQuery = default!;
    [Dependency] private EntityQuery<MoonlightZLevelAudioComponent> _pathQuery = default!;
    [Dependency] private EntityQuery<MoonlightZMapComponent> _zMapQuery = default!;

    private const float OpeningSearchRadius = 4f;
    private const float FloorDistance = 2f;
    private const float FloorVolumeLoss = 6f;
    private const float OpeningDistanceVolumeLoss = 2f;
    private const float WallVolumeLoss = 12f;
    private const float PvsRangeMargin = 2f;

    // Built on the simulation thread and read by the PVS workers.
    private readonly Dictionary<MapId, List<AudibleSource>> _audibleSources = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ActorComponent, ExpandPvsEvent>(OnExpandPvs);
        SubscribeLocalEvent<MapRemovedEvent>(OnMapRemoved);
    }

    private void OnExpandPvs(Entity<ActorComponent> listener, ref ExpandPvsEvent args)
    {
        var position = _transform.GetMapCoordinates(_zLevels.GetViewedTransform(listener));
        if (!_audibleSources.TryGetValue(position.MapId, out var sources))
            return;

        foreach (var source in sources)
        {
            if (source.Excluded == listener.Owner ||
                Vector2.DistanceSquared(position.Position, source.Opening) > source.RangeSquared ||
                !_audioQuery.HasComp(source.Entity))
            {
                continue;
            }

            (args.Entities ??= new()).Add(source.Entity);
        }
    }

    private void OnMapRemoved(MapRemovedEvent args)
    {
        _audibleSources.Remove(args.MapId);
    }

    /// <summary>
    /// Extends a range-based sound filter with listeners near openings on adjacent levels.
    /// </summary>
    public void AddAdjacentListeners(Filter filter, MapCoordinates source, float maxDistance)
    {
        if (!_map.TryGetMap(source.MapId, out var map) || !_zMapQuery.HasComp(map) || maxDistance <= FloorDistance)
            return;

        if (TryFindOpening(map.Value, source, maxDistance, 1, out var above, out var aboveDistance))
            filter.AddInRange(above, maxDistance - aboveDistance + PvsRangeMargin);

        if (TryFindOpening(map.Value, source, maxDistance, -1, out var below, out var belowDistance))
            filter.AddInRange(below, maxDistance - belowDistance + PvsRangeMargin);
    }

    public override void Update(float frameTime)
    {
        foreach (var list in _audibleSources.Values)
            list.Clear();

        var query = EntityQueryEnumerator<AudioComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var audio, out var xform))
        {
            if (audio.Global || (audio.Flags & AudioFlags.GridAudio) != 0 ||
                audio.IncludedEntities is { Count: 0 } || audio.Params.MaxDistance <= FloorDistance ||
                xform.MapUid is not { } map || !_zMapQuery.HasComp(map))
            {
                if (_pathQuery.HasComp(uid))
                    RemComp<MoonlightZLevelAudioComponent>(uid);
                continue;
            }

            var source = _transform.GetMapCoordinates(xform);
            var above = GetPath(map, source, audio, xform.ParentUid, 1);
            var below = GetPath(map, source, audio, xform.ParentUid, -1);
            if (above == null && below == null)
            {
                if (_pathQuery.HasComp(uid))
                    RemComp<MoonlightZLevelAudioComponent>(uid);
                continue;
            }

            var inOpenSpace = !_planetMapQuery.HasComp(map) &&
                              (!_map.TryFindGridAt(map, source.Position, out var gridUid, out var grid) ||
                               !_map.TryGetTileRef(gridUid, grid, source.Position, out var tile) || tile.Tile.IsEmpty);
            var projection = EnsureComp<MoonlightZLevelAudioComponent>(uid);
            if (projection.Above != above || projection.Below != below || projection.SourceInOpenSpace != inOpenSpace)
            {
                projection.Above = above;
                projection.Below = below;
                projection.SourceInOpenSpace = inOpenSpace;
                Dirty(uid, projection);
            }

            // Explicitly filtered streams already receive session overrides from the engine audio system.
            if (audio.IncludedEntities != null)
                continue;

            if (above is { } abovePath)
                AddAudibleSource(uid, audio, abovePath);
            if (below is { } belowPath)
                AddAudibleSource(uid, audio, belowPath);
        }
    }

    private MoonlightAudioPath? GetPath(EntityUid map, MapCoordinates source, AudioComponent audio, EntityUid parent, int offset)
    {
        if (!TryFindOpening(map, source, audio.Params.MaxDistance, offset, out var opening, out var additionalDistance))
            return null;

        var delta = opening.Position - source.Position;
        var distance = additionalDistance - FloorDistance;
        var volumeOffset = -FloorVolumeLoss - distance * OpeningDistanceVolumeLoss;
        if (distance > 0.1f && (audio.Flags & AudioFlags.NoOcclusion) == 0)
        {
            var ray = new CollisionRay(source.Position, delta / distance, _audio.OcclusionCollisionMask);
            volumeOffset -= _physics.IntersectRayPenetration(source.MapId, ray, distance, parent) * WallVolumeLoss;
        }

        return new MoonlightAudioPath(opening, volumeOffset, additionalDistance);
    }

    private bool TryFindOpening(
        EntityUid map,
        MapCoordinates source,
        float maxDistance,
        int offset,
        out MapCoordinates opening,
        out float additionalDistance)
    {
        opening = default;
        additionalDistance = 0f;
        if (!_zLevels.TryMapOffset(map, offset, out var target, out var targetMap) || targetMap.MapPaused ||
            !_biomes.TryFindMoonlightZLevelOpening(
                offset > 0 ? target.Owner : map,
                offset > 0 ? targetMap.MapId : source.MapId,
                source.Position,
                MathF.Min(OpeningSearchRadius, maxDistance - FloorDistance),
                out var position))
        {
            return false;
        }

        opening = new MapCoordinates(position, targetMap.MapId);
        additionalDistance = FloorDistance + Vector2.Distance(position, source.Position);
        return true;
    }

    private void AddAudibleSource(EntityUid uid, AudioComponent audio, MoonlightAudioPath path)
    {
        var map = path.Opening.MapId;
        if (!_audibleSources.TryGetValue(map, out var sources))
            _audibleSources.Add(map, sources = new());

        var range = audio.Params.MaxDistance - path.AdditionalDistance + PvsRangeMargin;
        sources.Add(new AudibleSource(uid, path.Opening.Position, range * range, audio.ExcludedEntity));
    }

    private readonly record struct AudibleSource(EntityUid Entity, Vector2 Opening, float RangeSquared, EntityUid? Excluded);
}
