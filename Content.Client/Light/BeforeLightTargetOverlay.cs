using Content.Client._Moonlight.ZLevels.Core; // Moonlight-Add
using Content.Client.Graphics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;

namespace Content.Client.Light;

/// <summary>
/// Handles an enlarged lighting target so content can use large blur radii.
/// </summary>
public sealed partial class BeforeLightTargetOverlay : Overlay
{
    public override OverlaySpace Space => OverlaySpace.BeforeLighting;

    [Dependency] private IClyde _clyde = default!;

    private readonly OverlayResourceCache<CachedResources> _resources = new();

    public Box2Rotated EnlargedBounds;

    /// <summary>
    /// In metres
    /// </summary>
    private float _skirting = 2f;

    public const int ContentZIndex = -10;

    public BeforeLightTargetOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = ContentZIndex;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        // Moonlight-Start
        if (args.Viewport.Eye is IMoonlightZLevelRenderQuality { UseDirectContentLightTarget: true })
        {
            // PlanetLightSystem clears the engine target to transparent. Restore map ambient light.
            EnlargedBounds = args.WorldBounds;
            args.WorldHandle.RenderInRenderTarget(
                args.Viewport.LightRenderTarget,
                static () => { },
                _clyde.GetClearColor(args.MapUid));
            return;
        }
        // Moonlight-End

        // Code is weird but I don't think engine should be enlarging the lighting render target arbitrarily either, maybe via cvar?
        // The problem is the blur has no knowledge of pixels outside the viewport so with a large enough blur radius you get sampling issues.
        var size = args.Viewport.LightRenderTarget.Size + (int) (_skirting * EyeManager.PixelsPerMeter);
        EnlargedBounds = args.WorldBounds.Enlarged(_skirting / 2f);

        var res = _resources.GetForViewport(args.Viewport, static _ => new CachedResources());

        // This just exists to copy the lightrendertarget and write back to it.
        if (res.EnlargedLightTarget?.Size != size)
        {
            res.EnlargedLightTarget?.Dispose(); // Moonlight-Add
            res.EnlargedLightTarget = _clyde
                .CreateRenderTarget(size, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "enlarged-light-copy");
        }

        args.WorldHandle.RenderInRenderTarget(res.EnlargedLightTarget,
            () =>
            {
            }, _clyde.GetClearColor(args.MapUid));
    }

    // Moonlight-Start
    /// <summary>Selects the content-light target and bounds for roofs and tile emission.</summary>
    internal IRenderTexture GetMoonlightLightTarget(in OverlayDrawArgs args, out Box2Rotated bounds)
    {
        if (args.Viewport.Eye is IMoonlightZLevelRenderQuality { UseDirectContentLightTarget: true })
        {
            bounds = args.WorldBounds;
            return args.Viewport.LightRenderTarget;
        }

        bounds = EnlargedBounds;
        return GetCachedForViewport(args.Viewport).EnlargedLightTarget;
    }
    // Moonlight-End

    internal CachedResources GetCachedForViewport(IClydeViewport viewport)
    {
        return _resources.GetForViewport(viewport,
            static _ => throw new InvalidOperationException(
                "Expected BeforeLightTargetOverlay to have created its resources"));
    }

    protected override void DisposeBehavior()
    {
        _resources.Dispose();

        base.DisposeBehavior();
    }

    internal sealed class CachedResources : IDisposable
    {
        public IRenderTexture EnlargedLightTarget = default!;

        public void Dispose()
        {
            EnlargedLightTarget?.Dispose();
        }
    }
}
