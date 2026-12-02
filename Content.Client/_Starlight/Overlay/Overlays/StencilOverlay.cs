// ReSharper disable CheckNamespace
// using System.Numerics; // Moonlight-Edit
using Robust.Client.Graphics;

namespace Content.Client.Overlays;

public sealed partial class StencilOverlay
{
    private void DrawWeatherIfEnabled(
        in OverlayDrawArgs args,
        EntityUid mapUid) // Moonlight-Edit
    {
        if (_weather.DrawWeather && _statusEffects.TryEffectsWithComp(mapUid, out _weatherSet))
            DrawWeather(args, _weatherSet); // Moonlight-Edit
    }
}
