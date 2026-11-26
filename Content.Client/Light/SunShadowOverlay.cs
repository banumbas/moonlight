using System.Numerics;
using Content.Client.Graphics;
using Content.Shared.Light.Components;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
// using Robust.Shared.Physics; // Moonlight-Edit
using Robust.Shared.Prototypes;

namespace Content.Client.Light;

public sealed partial class SunShadowOverlay : Overlay
{
    // private static readonly ProtoId<ShaderPrototype> MixShader = "Mix"; // Moonlight-Edit

    public override OverlaySpace Space => OverlaySpace.BeforeLighting;

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IPrototypeManager _protoManager = default!;
    private readonly EntityLookupSystem _lookup;
    private readonly SharedMapSystem _map;
    private readonly SharedTransformSystem _xformSys;

    private readonly HashSet<Entity<SunShadowCastComponent>> _shadows = new();

    private readonly OverlayResourceCache<CachedResources> _resources = new();

    public SunShadowOverlay()
    {
        IoCManager.InjectDependencies(this);
        _xformSys = _entManager.System<SharedTransformSystem>();
        _map = _entManager.System<SharedMapSystem>();
        _lookup = _entManager.System<EntityLookupSystem>();
        InitializeMoonlightSunShadows(); // Moonlight-Add
        ZIndex = AfterLightTargetOverlay.ContentZIndex + 1;
    }

    private List<Entity<MapGridComponent>> _grids = new();

    protected override void Draw(in OverlayDrawArgs args)
    {
        var viewport = args.Viewport;
        var eye = viewport.Eye;

        if (eye == null)
            return;

        // Moonlight-Start
        /*
        _grids.Clear();
        _map.FindGridsIntersecting(args.MapId,
            args.WorldBounds.Enlarged(SunShadowComponent.MaxLength),
            ref _grids);
        */
        // Moonlight-End

        var worldHandle = args.WorldHandle;
        var mapId = args.MapId;
        var worldBounds = args.WorldBounds;

        // Moonlight-Start
        /*
        var targetSize = viewport.LightRenderTarget.Size;
        var res = _resources.GetForViewport(args.Viewport, static _ => new CachedResources());

        if (res.Target?.Size != targetSize)
        {
            res.Target = _clyde
                .CreateRenderTarget(targetSize,
                    new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                    name: "sun-shadow-target");

            if (res.BlurTarget?.Size != targetSize)
            {
                res.BlurTarget = _clyde
                    .CreateRenderTarget(targetSize, new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb), name: "sun-shadow-blur");
            }
        }
        */
        // Moonlight-End

        var lightScale = viewport.LightRenderTarget.Size / (Vector2)viewport.Size;
        var scale = viewport.RenderScale / (Vector2.One / lightScale);

        // Moonlight-Start
        // foreach (var grid in _grids)
        foreach (var sunEntity in _sunShadows)
        // Moonlight-End
        {
            // Moonlight-Start
            // if (!_entManager.TryGetComponent(grid.Owner, out SunShadowComponent? sun))
            // {
            //     continue;
            // }
            var sun = sunEntity.Comp;
            // Moonlight-End

            var direction = sun.Direction;
            var alpha = Math.Clamp(sun.Alpha, 0f, 1f);

            // Moonlight-Start
            // Sunlight has already been filtered in BeforeDraw.
            // Nowhere to cast to so ignore it.
            // if (direction.Equals(Vector2.Zero) || alpha == 0f)
            //     continue;
            // Moonlight-End

            // Feature todo: dynamic shadows for mobs and trees. Also ideally remove the fake tree shadows.
            // TODO: Jittering still not quite perfect

            var expandedBounds = worldBounds.Enlarged(direction.Length() + 0.01f);

            // Moonlight-Start
            // _shadows.Clear();
            if (!TryPrepareSunShadowResources(viewport, mapId, expandedBounds, out var res))
                continue;
            // Moonlight-End

            // Draw shadow polys to stencil
            args.WorldHandle.RenderInRenderTarget(res.Target,
                () =>
                {
                    var invMatrix =
                        res.Target.GetWorldToLocalMatrix(eye, scale);
                    // Moonlight-Start
                    /*
                    var indices = new Vector2[PhysicsConstants.MaxPolygonVertices * 2];

                    // Go through shadows in range.

                    // For each one we:
                    // - Get the original vertices.
                    // - Extrapolate these along the sun direction.
                    // - Combine the above into 1 single polygon to draw.

                    // Note that this is range-limited for accuracy; if you set it too high it will clip through walls or other undesirable entities.
                    // This is probably not noticeable most of the time but if you want something "accurate" you'll want to code a solution.
                    // Ideally the CPU would have its own shadow-map copy that we could just ray-cast each vert into though
                    // You might need to batch verts or the likes as this could get expensive.
                    _lookup.GetEntitiesIntersecting(mapId, expandedBounds, _shadows);

                    foreach (var ent in _shadows)
                    {
                        var xform = _entManager.GetComponent<TransformComponent>(ent.Owner);
                        var (worldPos, worldRot) = _xformSys.GetWorldPositionRotation(xform);
                        // Need no rotation on matrix as sun shadow direction doesn't care.
                        var worldMatrix = Matrix3x2.CreateTranslation(worldPos);
                        var renderMatrix = Matrix3x2.Multiply(worldMatrix, invMatrix);
                        var pointCount = ent.Comp.Points.Length;

                        Array.Copy(ent.Comp.Points, indices, pointCount);

                        for (var i = 0; i < pointCount; i++)
                        {
                            // Update point based on entity rotation.
                            indices[i] = worldRot.RotateVec(indices[i]);

                            // Add the offset point by the sun shadow direction.
                            indices[pointCount + i] = indices[i] + direction;
                        }

                        var points = PhysicsHull.ComputePoints(indices, pointCount * 2);
                        worldHandle.SetTransform(renderMatrix);

                        worldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleFan, points, Color.White);
                    }
                    */
                    DrawSunShadowPolygons(worldHandle, invMatrix, direction);
                    // Moonlight-End
                },
                Color.Transparent);

            // Slightly blur it just to avoid aliasing issues on the later viewport-wide blur.
            // Moonlight-Start
            // _clyde.BlurRenderTarget(viewport, res.Target, res.BlurTarget!, eye, 1f);
            _clyde.BlurRenderTarget(viewport, res.Target, res.BlurTarget, eye, 1f);
            // Moonlight-End

            // Draw stencil (see roofoverlay).
            args.WorldHandle.RenderInRenderTarget(viewport.LightRenderTarget,
                () =>
                {
                    var invMatrix =
                        viewport.LightRenderTarget.GetWorldToLocalMatrix(eye, scale);

                    PrepareSunShadowRoofStencil(worldHandle, invMatrix, worldBounds); // Moonlight-Add

                    worldHandle.SetTransform(invMatrix);

                    // Moonlight-Start
                    // var maskShader = _protoManager.Index(MixShader).Instance();
                    // worldHandle.UseShader(maskShader);
                    worldHandle.UseShader(_unroofedMixShader);
                    // Moonlight-End

                    worldHandle.DrawTextureRect(res.Target.Texture, worldBounds, Color.Black.WithAlpha(alpha));
                    FinishMoonlightSunShadowPass(worldHandle, invMatrix, worldBounds); // Moonlight-Add
                }, null);
        }
    }

    protected override void DisposeBehavior()
    {
        _stencilRestoreShader.Dispose(); // Moonlight-Add
        _resources.Dispose();

        base.DisposeBehavior();
    }

    private sealed class CachedResources : IDisposable
    {
        public IRenderTexture? BlurTarget;
        public IRenderTexture? Target;

        public void Dispose()
        {
            BlurTarget?.Dispose();
            Target?.Dispose();
        }
    }
}
