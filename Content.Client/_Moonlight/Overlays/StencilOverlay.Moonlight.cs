using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Salvage;
using Content.Shared.StatusEffectNew.Components;
using Content.Shared.Weather;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace Content.Client.Overlays;

public sealed partial class StencilOverlay
{
    private readonly HashSet<Vector2i> _weatherRoofEntityTiles = new();
    private RoofComponent? _weatherGridRoof;

    private IRenderTexture GetMoonlightWeatherStencil(in OverlayDrawArgs args)
    {
        return _gridStencil.GetTileStencil(args,
            "weather-blocked",
            "weather-blocked-grid-stencil",
            IsMoonlightWeatherBlocked,
            PrepareMoonlightWeatherGrid);
    }

    private bool IsMoonlightWeatherBlocked(Entity<MapGridComponent> grid, TileRef tile)
    {
        return !_weather.CanWeatherAffect((grid.Owner, grid.Comp, _weatherGridRoof), tile,
            _weatherRoofEntityTiles.Contains(tile.GridIndices));
    }

    private void PrepareMoonlightWeatherGrid(Entity<MapGridComponent> grid, Box2 bounds)
    {
        _weatherRoofEntityTiles.Clear();
        if (_entManager.TryGetComponent(grid.Owner, out _weatherGridRoof))
            _entManager.System<SharedRoofSystem>().GetRoofEntityTiles(grid, bounds, _weatherRoofEntityTiles);
    }

    /// <summary>
    /// Keeps the restricted-range target out of ordinary viewports, including lower Z-level views.
    /// </summary>
    private void DrawMoonlightRestrictedRange(in OverlayDrawArgs args, RestrictedRangeComponent range)
    {
        var invMatrix = args.Viewport.GetWorldToLocalMatrix();
        var res = _resources.GetForViewport(args.Viewport, static _ => new CachedResources());

        if (res.Blep?.Texture.Size != args.Viewport.Size)
        {
            res.Blep?.Dispose();
            res.Blep = _clyde.CreateRenderTarget(args.Viewport.Size,
                new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                name: "weather-stencil");
        }

        DrawRestrictedRange(args, res, range, invMatrix);
    }

    private static bool HasMoonlightWeatherSprites(
        HashSet<Entity<WeatherStatusEffectComponent, StatusEffectComponent>> weathers)
    {
        foreach (var weather in weathers)
        {
            if (weather.Comp1.Sprite != null)
                return true;
        }

        return false;
    }
}
