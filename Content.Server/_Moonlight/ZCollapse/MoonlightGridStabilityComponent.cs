namespace Content.Server._Moonlight.ZCollapse;

/// <summary>Structural support and collapse timers for a participating grid in a Z-network.</summary>
[RegisterComponent]
public sealed partial class MoonlightGridStabilityComponent : Component
{
    /// <summary>Positive stability values from the last completed calculation.</summary>
    [ViewVariables]
    public readonly Dictionary<Vector2i, int> Stability = new();

    /// <summary>Currently anchored <see cref="MoonlightGridStabilityCoreComponent"/> entities on this grid.</summary>
    [ViewVariables]
    public readonly HashSet<EntityUid> Cores = new();

    /// <summary>Currently anchored <see cref="MoonlightGridStabilitySupportComponent"/> entities on this grid.</summary>
    [ViewVariables]
    public readonly HashSet<EntityUid> Supports = new();

    /// <summary>Non-natural tiles tracked across construction and destruction events.</summary>
    public readonly HashSet<Vector2i> ConstructedTiles = new();

    /// <summary>Original map tiles protected from collapse until they gain support or are replaced.</summary>
    public readonly HashSet<Vector2i> UnsupportedMapTiles = new();

    /// <summary>Deadline for removing the top layer of each unsupported tile.</summary>
    [ViewVariables]
    public readonly Dictionary<Vector2i, TimeSpan> PendingCollapses = new();
}
