using System.Numerics;
using Content.Client._Starlight.Audio;
using Content.Shared._Moonlight.ZLevels.Audio;
using Robust.Client.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Client._Moonlight.ZLevels.Audio;

public sealed partial class MoonlightZLevelAudioSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private VacuumHearingSystem _vacuumHearing = default!;
    [Dependency] private EntityQuery<MoonlightZLevelAudioComponent> _projectionQuery = default!;
    [Dependency] private EntityQuery<PhysicsComponent> _physicsQuery = default!;

    public override void Initialize()
    {
        base.Initialize();
        _audio.ProcessStreamOverride += ProcessStream;
    }

    public override void Shutdown()
    {
        _audio.ProcessStreamOverride -= ProcessStream;
        base.Shutdown();
    }

    // The engine invokes this on its audio workers. Keep the usual spatial processing for sounds on the listener's map.
    private void ProcessStream(EntityUid uid, AudioComponent audio, TransformComponent xform, MapCoordinates listener)
    {
        if (!audio.Started)
        {
            audio.Started = true;
            audio.StartPlaying();
        }

        var crossMap = xform.MapID != listener.MapId;
        if (audio.Global)
        {
            if (crossMap && xform.MapID != MapId.Nullspace)
                audio.Gain = 0f;
            else
                audio.Volume = audio.Params.Volume;
            return;
        }

        MoonlightAudioPath? path = null;
        var sourceInOpenSpace = false;
        if (crossMap)
        {
            if (xform.MapID != MapId.Nullspace && _projectionQuery.TryComp(uid, out var projection))
            {
                path = MoonlightAudioPath.GetForMap(projection, listener.MapId);
                sourceInOpenSpace = projection.SourceInOpenSpace;
            }

            if (path == null)
            {
                audio.Gain = 0f;
                return;
            }
        }

        var parent = xform.ParentUid;
        var position = path?.Opening.Position ?? ((audio.Flags & AudioFlags.GridAudio) != 0
            ? _map.GetGridPosition(parent)
            : _transform.GetWorldPosition(xform));
        var delta = position - listener.Position;
        var distance = delta.Length();
        if (_audio.GetAudioDistance(distance + (path?.AdditionalDistance ?? 0f)) > audio.MaxDistance)
        {
            audio.Gain = 0f;
            return;
        }

        if (distance > 0f && distance < 0.01f)
        {
            position = listener.Position;
            delta = Vector2.Zero;
            distance = 0f;
        }

        audio.Volume = audio.Params.Volume + (path?.VolumeOffset ?? 0f);
        if ((audio.Flags & AudioFlags.NoOcclusion) != 0)
            audio.Occlusion = 0f;
        else if (path is { } projectedPath)
            audio.Occlusion = _vacuumHearing.GetProjectedOcclusion(listener, delta, distance, projectedPath.Opening, sourceInOpenSpace);
        else
            audio.Occlusion = _audio.GetOcclusion(listener, delta, distance, parent);
        audio.Position = position;

        if (crossMap)
            audio.Velocity = Vector2.Zero;
        else if (_physicsQuery.TryComp(parent, out var physics))
            audio.Velocity = _physics.GetMapLinearVelocity(parent, physics);
    }
}
