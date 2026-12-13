#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Shared.Tiles;

/// <summary>Raised on the target grid before floor placement to prepare a streamed terrain cell.</summary>
[ByRefEvent]
public readonly record struct MoonlightPrepareFloorPlacementEvent(Vector2i Tile);
