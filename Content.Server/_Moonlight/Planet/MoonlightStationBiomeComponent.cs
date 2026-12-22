using Content.Shared.Parallax.Biomes;
using Robust.Shared.Prototypes;

namespace Content.Server._Moonlight.Planet;

/// <summary>
/// Defines the station's surface biome and optional underground levels.
/// </summary>
[RegisterComponent, Access(typeof(MoonlightStationBiomeSystem))]
public sealed partial class MoonlightStationBiomeComponent : Component
{
    [DataField(required: true)]
    public ProtoId<BiomeTemplatePrototype> Biome = "GrasslandsMoonlight";

    [DataField]
    public int? Seed;

    [DataField]
    public Color MapLightColor = Color.FromHex("#D8B059");

    [DataField]
    public string? Parallax;

    [DataField]
    public List<MoonlightUndergroundLevelData> UndergroundLevels = new();
}

[DataDefinition]
public sealed partial class MoonlightUndergroundLevelData
{
    [DataField(required: true)]
    public int Depth;

    /// <summary>Omit on levels that have an environment but no procedural terrain.</summary>
    [DataField]
    public ProtoId<BiomeTemplatePrototype>? Biome;

    [DataField]
    public bool LoadEntities;

    [DataField]
    public bool LoadDecals;

    /// <summary>Ambient light where an upper level blocks the sky.</summary>
    [DataField]
    public Color MapLightColor = Color.FromHex("#050505");

    [DataField]
    public float Temperature = 293.15f;

    [DataField]
    public string Parallax = "Dirt";
}
