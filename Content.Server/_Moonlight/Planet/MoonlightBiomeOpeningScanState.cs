namespace Content.Server._Moonlight.Planet;

public readonly record struct MoonlightBiomeOpeningScanKey(
    Vector2i RequiredFirstChunk,
    Vector2i RequiredLastChunk,
    Vector2i FirstTile,
    Vector2i LastTile);

/// <summary>A resumable scan of openings through which lower Z-levels are visible.</summary>
public sealed class MoonlightBiomeOpeningScanState
{
    /// <summary>First and last chunks that must finish loading before the scan begins.</summary>
    public readonly Vector2i RequiredFirstChunk;
    public readonly Vector2i RequiredLastChunk;

    /// <summary>Inclusive tile bounds with the renderer's padding.</summary>
    public readonly Vector2i FirstTile;
    public readonly Vector2i LastTile;

    public Vector2i NextChunk;
    public Vector2i NextOpeningChunk;

    public readonly Dictionary<Vector2i, ulong> OpeningChunkMasks = new();

    public bool ExactQueryCached;
    public Vector2i ExactQueryFirstTile;
    public Vector2i ExactQueryLastTile;
    public bool ExactQueryHasOpening;
    public Vector2i ExactQueryFirstOpeningTile;
    public Vector2i ExactQueryLastOpeningTile;

    /// <summary>Tile changes invalidate both partial and completed scans.</summary>
    public ulong Revision;

    public MoonlightBiomeOpeningScanPhase Phase;

    public int LastRequestGeneration;
    public TimeSpan LastRequestTime;

    public MoonlightBiomeOpeningScanState(
        Vector2i requiredFirstChunk,
        Vector2i requiredLastChunk,
        Vector2i firstTile,
        Vector2i lastTile,
        ulong revision,
        int requestGeneration,
        TimeSpan requestTime)
    {
        RequiredFirstChunk = requiredFirstChunk;
        RequiredLastChunk = requiredLastChunk;
        FirstTile = firstTile;
        LastTile = lastTile;
        NextChunk = requiredFirstChunk;
        NextOpeningChunk = requiredFirstChunk;
        Revision = revision;
        LastRequestGeneration = requestGeneration;
        LastRequestTime = requestTime;
    }
}

public enum MoonlightBiomeOpeningScanPhase : byte
{
    WaitingForChunks,
    Scanning,
    Complete,
}
