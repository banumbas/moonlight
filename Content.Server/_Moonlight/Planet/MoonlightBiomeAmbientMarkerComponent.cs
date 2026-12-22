using Content.Server.Parallax;

namespace Content.Server._Moonlight.Planet;

[RegisterComponent, Access(typeof(BiomeSystem))]
public sealed partial class MoonlightBiomeAmbientMarkerComponent : Component
{
    [DataField]
    public bool PlayerTouched;
}
