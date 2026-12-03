using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared.Light.Components;
using Content.Shared.Parallax.Biomes;
using Robust.Client.Graphics;

namespace Content.Client._Moonlight.Light;

internal static class MoonlightLighting
{
    /// <summary>
    /// When a pass preserves the color buffer, pixels through openings may belong to a different
    /// map from the viewport's light buffer.
    /// </summary>
    internal static bool HasSingleMapColor(IClydeViewport viewport)
        => viewport.ClearColor.HasValue;

    internal static bool AllowsSpaceLighting(IEntityManager entities, EntityUid map)
    {
        return !entities.HasComponent<MoonlightZMapComponent>(map)
            && !entities.HasComponent<BiomeComponent>(map)
            && !(entities.HasComponent<LightCycleComponent>(map) && entities.HasComponent<SunShadowComponent>(map));
    }
}
