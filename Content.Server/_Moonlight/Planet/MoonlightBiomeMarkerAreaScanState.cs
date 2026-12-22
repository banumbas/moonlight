using Robust.Shared.Collections;

namespace Content.Server._Moonlight.Planet;

/// <summary>
/// Scans a marker area in row order before drawing random placements from its seed.
/// </summary>
public sealed class MoonlightBiomeMarkerAreaScanState
{
    public readonly string Layer;
    public readonly Vector2i MarkerChunk;
    public readonly bool Forced;
    public readonly Box2i Bounds;
    public readonly int Count;
    public readonly int MarkerSeed;
    public readonly Random Random;

    public MoonlightBiomeMarkerAreaScanPhase Phase;
    public int NextCell;
    public readonly HashSet<Vector2i> RemainingTiles = new();
    public readonly Dictionary<Vector2i, EntityUid?> NodeEntities = new();
    public readonly Dictionary<Vector2i, string?> NodeMasks = new();
    public readonly Dictionary<Vector2i, EntityUid> ReplaceableEntities = new();

    public ValueList<Vector2i> Frontier = new(32);
    public int GroupIndex;
    public int GroupRemaining;
    public bool GroupStarted;

    public bool SeedPickActive;
    public int SeedPickTarget;
    public int SeedPickCursor;
    public HashSet<Vector2i>.Enumerator SeedEnumerator;

    public readonly HashSet<EntityUid> EntitiesToDelete = new();
    public readonly Dictionary<Vector2i, Dictionary<string, List<Vector2i>>> PendingMarkers = new();

    public MoonlightBiomeMarkerAreaScanState(
        string layer,
        Vector2i markerChunk,
        bool forced,
        Box2i bounds,
        int count,
        int markerSeed)
    {
        Layer = layer;
        MarkerChunk = markerChunk;
        Forced = forced;
        Bounds = bounds;
        Count = count;
        MarkerSeed = markerSeed;
        Random = new Random(markerSeed);
    }
}

public enum MoonlightBiomeMarkerAreaScanPhase : byte
{
    Scanning,
    Selecting,
}
