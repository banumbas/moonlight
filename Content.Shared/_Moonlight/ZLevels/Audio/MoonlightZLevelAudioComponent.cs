using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.ZLevels.Audio;

/// <summary>Acoustic paths from a positional source to adjacent Z-levels.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class MoonlightZLevelAudioComponent : Component
{
    /// <summary>The opening and attenuation for listeners on the level above.</summary>
    [AutoNetworkedField]
    public MoonlightAudioPath? Above;

    /// <summary>The opening and attenuation for listeners on the level below.</summary>
    [AutoNetworkedField]
    public MoonlightAudioPath? Below;

    /// <summary>Whether the original sound came from open space on its own level.</summary>
    [AutoNetworkedField]
    public bool SourceInOpenSpace;
}

/// <summary>Opening position and attenuation for a sound heard from another level.</summary>
[Serializable, NetSerializable]
public readonly record struct MoonlightAudioPath(MapCoordinates Opening, float VolumeOffset, float AdditionalDistance)
{
    /// <summary>Returns the sound path to the listener's map, if one exists.</summary>
    public static MoonlightAudioPath? GetForMap(MoonlightZLevelAudioComponent audio, MapId map)
    {
        if (audio.Above is { } above && above.Opening.MapId == map)
            return above;
        if (audio.Below is { } below && below.Opening.MapId == map)
            return below;
        return null;
    }
}
