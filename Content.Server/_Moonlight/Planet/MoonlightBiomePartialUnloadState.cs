namespace Content.Server._Moonlight.Planet;

/// <summary>Saved progress for resuming an unload or restoring a chunk that returned to view.</summary>
[DataDefinition]
public sealed partial class MoonlightBiomePartialUnloadState
{
    [DataField]
    public MoonlightBiomePartialUnloadPhase Phase;

    /// <summary>Only these cells need their entities respawned on rollback.</summary>
    [DataField]
    public HashSet<Vector2i> RemovedEntityCells = new();

    /// <summary>Rollback must resume generation from the saved cursor for incomplete chunks.</summary>
    [DataField]
    public bool WasPartial;

    [DataField]
    public int PartialCursor;

    [DataField]
    public ulong PriorityCells;

    /// <summary>Cells generated before unload began. Untouched cells must stay eligible for generation.</summary>
    [DataField]
    public ulong MaterializedCells;

    /// <summary>Next cell to inspect. Tiles stay in place until the commit phase.</summary>
    [DataField]
    public int FinalizeCursor;

    /// <summary>Tiles to recheck for edits and anchored entities before clearing.</summary>
    [DataField]
    public ulong ClearableCells;
}

public enum MoonlightBiomePartialUnloadPhase : byte
{
    Entities,
    Finalize,
    Restoring,

    // Keep Restoring at its original index for existing saves.
    Commit,
}
