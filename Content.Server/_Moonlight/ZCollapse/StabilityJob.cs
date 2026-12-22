using System.Threading;
using System.Threading.Tasks;
using Robust.Shared.CPUJob.JobQueues;
using StabilityNode = (Robust.Shared.GameObjects.EntityUid Grid, Robust.Shared.Maths.Vector2i Tile);

namespace Content.Server._Moonlight.ZCollapse;

/// <summary>
/// Flood-fills one Z-network from a snapshot that can span multiple ticks.
/// Computing all floors together prevents supports from sustaining each other with stale values.
/// </summary>
public sealed class StabilityJob(
    double maxTime,
    HashSet<StabilityNode> liveNodes,
    List<(EntityUid Grid, Vector2i Tile, int Value)> coreSeeds,
    Dictionary<(EntityUid, Vector2i), List<(StabilityNode Node, int Strength, int Loss)>> bridges,
    CancellationToken cancellation = default)
    : Job<Dictionary<StabilityNode, int>>(maxTime, cancellation)
{
    private const int BatchSize = 256;

    protected override async Task<Dictionary<StabilityNode, int>?> Process()
    {
        var stability = new Dictionary<StabilityNode, int>();
        var queue = new Queue<(StabilityNode Node, int Value)>();

        MoonlightStabilityFloodFill.SeedCores(stability, queue, liveNodes, coreSeeds);

        while (MoonlightStabilityFloodFill.Process(queue, stability, liveNodes, bridges, BatchSize) > 0)
        {
            await SuspendIfOutOfTime();
        }

        return stability;
    }
}
