using Content.Server.Parallax;
using Content.Shared.Parallax.Biomes;

namespace Content.Server._Moonlight.Planet;

/// <summary>
/// Streams terrain around viewers. Cells needed for physics load first, then nearby chunks load in slices.
/// </summary>
[RegisterComponent, Access(typeof(BiomeSystem))]
public sealed partial class MoonlightBiomeStreamingComponent : Component
{
    #region Streaming settings

    /// <summary>Whether to restore grid splitting when streaming stops. Survives map saves.</summary>
    [DataField]
    public bool RestoreGridSplitting;

    /// <summary>Target number of load slices and completed unloads per tick.</summary>
    [DataField]
    public int BackgroundChunksPerTick = 4;

    /// <summary>Maximum cells generated in a single background pass.</summary>
    [DataField]
    public int BackgroundCellsPerSlice = 8;

    /// <summary>Independent spawn limit for entity-heavy chunks.</summary>
    [DataField]
    public int BackgroundEntitySpawnsPerTick = 4;

    /// <summary>Radius in tiles loaded around a viewer before physics.</summary>
    [DataField]
    public int ViewerSafetyRadius = 1;

    /// <summary>Physics ticks covered by the viewer's projected movement.</summary>
    [DataField]
    public int ViewerPredictionTicks = 2;

    /// <summary>Extra distance in metres for contact edges and acceleration.</summary>
    [DataField]
    public float ViewerSafetyMargin = 0.05f;

    /// <summary>Radius in tiles to preload on neighbouring Z-levels. Zero disables prefetch.</summary>
    [DataField]
    public int AdjacentLevelPrefetchRadius = 4;

    /// <summary>How long to retain chunks after they leave the prefetch radius.</summary>
    [DataField]
    public TimeSpan AdjacentPrefetchCacheDuration = TimeSpan.FromSeconds(2);

    /// <summary>Prefetched chunks count towards <see cref="MaxZLevelCachedChunks"/>.</summary>
    [DataField]
    public int MaxAdjacentPrefetchCachedChunks = 8;

    /// <summary>Target entity count per unload or restore pass. Entities on one tile stay together.</summary>
    [DataField]
    public int UnloadEntitiesPerSlice = 4;

    /// <summary>Maximum tiles checked for removal in one pass.</summary>
    [DataField]
    public int UnloadCellsPerSlice = 16;

    /// <summary>Per-tick entity budget shared by unloading and restoration.</summary>
    [DataField]
    public int UnloadEntitiesPerTick = 16;

    /// <summary>Backlog threshold for prioritising unloads over new loads.</summary>
    [DataField]
    public int MaxUnloadBacklogBeforeThrottling = 8;

    /// <summary>Maximum pending marker nodes spawned in one pass.</summary>
    [DataField]
    public int MarkerNodesPerSlice = 2;

    /// <summary>Maximum cells inspected in one marker placement pass.</summary>
    [DataField]
    public int MarkerAreaCellsPerSlice = 64;

    /// <summary>Maximum chunk checks or opening masks processed per pass.</summary>
    [DataField]
    public int OpeningCellsPerSlice = 64;

    /// <summary>Grace period after a chunk leaves the active set.</summary>
    [DataField]
    public TimeSpan UnloadDelay = TimeSpan.FromSeconds(1);

    /// <summary>How long to retain chunks after their Z-level leaves view.</summary>
    [DataField]
    public TimeSpan ZLevelCacheDuration = TimeSpan.FromSeconds(10);

    /// <summary>Combined limit for recently viewed and prefetched chunks.</summary>
    [DataField]
    public int MaxZLevelCachedChunks = 64;

    /// <summary>Lifetime of unused opening scans, including unfinished scans.</summary>
    [DataField]
    public TimeSpan OpeningCacheDuration = TimeSpan.FromSeconds(10);

    /// <summary>Opening scans retained per biome grid.</summary>
    [DataField]
    public int MaxOpeningCacheEntries = 32;

    /// <summary>All active biome grids share the smallest configured time budget per tick.</summary>
    [DataField]
    public TimeSpan WorkBudget = TimeSpan.FromMilliseconds(1);

    #endregion

    #region Saved chunk progress

    /// <summary>Next sequential cell to generate in each unfinished chunk.</summary>
    [DataField]
    public Dictionary<Vector2i, int> PartialLoads = new();

    /// <summary>Bit mask of cells generated ahead of <see cref="PartialLoads"/> for viewer safety.</summary>
    [DataField]
    public Dictionary<Vector2i, ulong> PriorityLoadedCells = new();

    /// <summary>Bit mask of written tiles, including cells still waiting for entities.</summary>
    [DataField]
    public Dictionary<Vector2i, ulong> MaterializedCells = new();

    /// <summary>Chunks absent from <see cref="BiomeComponent.LoadedChunks"/> until unload or rollback finishes.</summary>
    [DataField]
    public Dictionary<Vector2i, MoonlightBiomePartialUnloadState> PartialUnloads = new();

    #endregion

    #region Viewers and chunk retention

    /// <summary>Chunks containing a physical viewer.</summary>
    public readonly HashSet<Vector2i> ViewerChunks = new();

    /// <summary>Cells required for movement and landing before the next physics step.</summary>
    public readonly HashSet<Vector2i> ViewerCells = new();

    /// <summary>Adjacent chunks retained for landing cells only, outside the render set.</summary>
    public readonly HashSet<Vector2i> LandingChunks = new();

    /// <summary>Chunks requested beyond the landing cells on neighbouring levels.</summary>
    public readonly HashSet<Vector2i> AdjacentPrefetchChunks = new();

    /// <summary>Previous requests used to identify chunks leaving prefetch range.</summary>
    public readonly HashSet<Vector2i> PreviousAdjacentPrefetchChunks = new();

    /// <summary>Entries in <see cref="CachedZChunks"/> retained only for prefetch.</summary>
    public readonly HashSet<Vector2i> CachedAdjacentPrefetchChunks = new();

    /// <summary>Chunk origins used to prioritise nearby terrain.</summary>
    public readonly List<Vector2i> ViewerCenters = new();

    /// <summary>Next viewer in the background loading rotation.</summary>
    public int ViewerCursor;

    /// <summary>Earliest unload time by chunk.</summary>
    public readonly Dictionary<Vector2i, TimeSpan> PendingUnloads = new();

    /// <summary>Cache expiry by chunk, including prefetch entries.</summary>
    public readonly Dictionary<Vector2i, TimeSpan> CachedZChunks = new();

    /// <summary>Last tick's visible, landing and prefetch chunks. Only departing chunks need unload checks.</summary>
    public readonly HashSet<Vector2i> PreviousActiveChunks = new();

    /// <summary>The first pass reconciles loaded chunks, including those restored from a save.</summary>
    public bool UnloadTrackingInitialized;

    #endregion

    #region Marker placement and opening scans

    /// <summary>An unfinished scan can restart after a map reload because it has no world effects yet.</summary>
    public MoonlightBiomeMarkerAreaScanState? MarkerAreaScan;

    /// <summary>Generated markers indexed by chunk origin and tile.</summary>
    [DataField]
    public Dictionary<Vector2i, Dictionary<Vector2i, MoonlightBiomeMarkerCellState>> MarkerCells = new();

    /// <summary>Modified areas excluded from regeneration, grouped by marker layer.</summary>
    [DataField]
    public Dictionary<string, HashSet<Vector2i>> PinnedMarkerAreas = new();

    /// <summary>Viewers requesting the same tile bounds share one scan.</summary>
    public readonly Dictionary<MoonlightBiomeOpeningScanKey, MoonlightBiomeOpeningScanState> OpeningScans = new();

    /// <summary>Identifies scans requested during the current viewer collection pass.</summary>
    public int OpeningScanGeneration;

    #endregion
}
