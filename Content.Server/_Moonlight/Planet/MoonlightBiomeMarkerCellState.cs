namespace Content.Server._Moonlight.Planet;

/// <summary>Entities spawned for a marker and the original state used to detect modifications.</summary>
[DataDefinition]
public sealed partial class MoonlightBiomeMarkerCellState
{
    [DataField]
    public string Layer = string.Empty;

    [DataField]
    public string Prototype = string.Empty;

    [DataField]
    public Vector2i MarkerChunk;

    [DataField]
    public HashSet<EntityUid> Entities = new();

    [DataField]
    public EntityUid Root;

    [DataField]
    public bool Modified;

    // Transient values for comparing the root entity against its state at spawn.
    public Dictionary<string, IComponent>? BaselineComponents;
    public HashSet<string>? BaselineComponentNames;
    public HashSet<EntityUid>? BaselineChildren;
    public HashSet<string>? BaselineFactions;
    public HashSet<string>? BaselineTags;
    public HashSet<string>? BaselineSolutionContainers;
    public string? BaselineName;
    public string? BaselineDescription;
}
