using System.Numerics;
using Content.Client.Resources;
using Content.Shared._Moonlight.ZCollapse.Events;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Client._Moonlight.ZCollapse.Overlays;

/// <summary>
/// Shows tile strength in world space. Red zeroes mark unsupported construction.
/// Protected map tiles have a cyan fill and a P label.
/// </summary>
public sealed partial class MoonlightZCollapseDebugOverlay : Overlay
{
    [Dependency] private IEntityManager _entityManager = default!;
    [Dependency] private IResourceCache _cache = default!;

    private const int WhiteCap = 20;
    private const float MinSupportedBrightness = 0.6f;

    private readonly MoonlightZCollapseClientSystem _collapse;
    private readonly SharedTransformSystem _transform;
    private readonly SharedMapSystem _mapSystem;
    private readonly Font _font;

    public override OverlaySpace Space => OverlaySpace.WorldSpace | OverlaySpace.ScreenSpace;

    public MoonlightZCollapseDebugOverlay()
    {
        IoCManager.InjectDependencies(this);

        _collapse = _entityManager.System<MoonlightZCollapseClientSystem>();
        _transform = _entityManager.System<SharedTransformSystem>();
        _mapSystem = _entityManager.System<SharedMapSystem>();

        _font = _cache.GetFont("/Fonts/NotoSans/NotoSans-Regular.ttf", 8);
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        switch (args.Space)
        {
            case OverlaySpace.WorldSpace:
                DrawFill(args);
                break;
            case OverlaySpace.ScreenSpace:
                DrawText(args);
                break;
        }
    }

    private void DrawFill(in OverlayDrawArgs args)
    {
        if (_collapse.Grids == null)
            return;

        var handle = args.WorldHandle;

        foreach (var (netGrid, tiles) in _collapse.Grids)
        {
            var gridUid = _entityManager.GetEntity(netGrid);
            if (!_entityManager.TryGetComponent<TransformComponent>(gridUid, out var gridXform) ||
                gridXform.MapID != args.MapId)
            {
                continue;
            }

            handle.SetTransform(_transform.GetWorldMatrix(gridUid));

            foreach (var (tile, stability) in tiles)
            {
                var bounds = Box2.FromDimensions(new Vector2(tile.X, tile.Y), Vector2.One);
                handle.DrawRect(bounds, GetTileColor(stability).WithAlpha(0.35f));
            }
        }

        handle.SetTransform(Matrix3x2.Identity);
    }

    private static Color GetTileColor(int stability)
    {
        if (stability == MoonlightZCollapseOverlaySnapshotEvent.ProtectedMapTile)
            return Color.Aqua;

        if (stability == 0)
            return Color.Red;

        // Reserve pure red for zero, even at the weakest positive strength.
        var strength = Math.Clamp((stability - 1f) / (WhiteCap - 1f), 0f, 1f);
        var brightness = MinSupportedBrightness + (1f - MinSupportedBrightness) * strength;
        return Color.InterpolateBetween(Color.Red, Color.White, brightness);
    }

    private void DrawText(in OverlayDrawArgs args)
    {
        if (_collapse.Grids == null || args.ViewportControl == null)
            return;

        var handle = args.ScreenHandle;

        foreach (var (netGrid, tiles) in _collapse.Grids)
        {
            var gridUid = _entityManager.GetEntity(netGrid);
            if (!_entityManager.TryGetComponent<MapGridComponent>(gridUid, out var grid) ||
                !_entityManager.TryGetComponent<TransformComponent>(gridUid, out var gridXform) ||
                gridXform.MapID != args.MapId)
            {
                continue;
            }

            foreach (var (tile, stability) in tiles)
            {
                var worldPos = _mapSystem.GridTileToWorldPos(gridUid, grid, tile);
                var screenPos = args.ViewportControl.WorldToScreen(worldPos);
                var label = stability == MoonlightZCollapseOverlaySnapshotEvent.ProtectedMapTile
                    ? "P"
                    : stability.ToString();
                handle.DrawString(_font, screenPos, label, Color.Black);
            }
        }
    }
}
