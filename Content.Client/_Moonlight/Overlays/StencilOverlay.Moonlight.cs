using Content.Shared.Salvage;
using Content.Shared.StatusEffectNew.Components;
using Content.Shared.Weather;
using Robust.Client.Graphics;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace Content.Client.Overlays;

public sealed partial class StencilOverlay
{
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
