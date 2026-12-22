using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.ZCollapse.Events;

/// <summary>Enables or disables the stability overlay for one client.</summary>
[Serializable, NetSerializable]
public sealed class MoonlightZCollapseOverlayToggledEvent(bool isEnabled) : EntityEventArgs
{
    public readonly bool IsEnabled = isEnabled;
}

/// <summary>Replaces the overlay data for each grid included in this update.</summary>
[Serializable, NetSerializable]
public sealed class MoonlightZCollapseOverlaySnapshotEvent(
    Dictionary<NetEntity, Dictionary<Vector2i, int>> grids) : EntityEventArgs
{
    /// <summary>An authored tile without support that is exempt from collapse until supported or replaced.</summary>
    public const int ProtectedMapTile = -1;

    /// <summary>
    /// Stability by grid and tile. Zero marks unsupported construction, positive values show strength,
    /// and <see cref="ProtectedMapTile"/> marks exempt construction. Empty cells are omitted.
    /// </summary>
    public readonly Dictionary<NetEntity, Dictionary<Vector2i, int>> Grids = grids;
}
