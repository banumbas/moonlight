/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;

// Namespace does not match folder structure
#pragma warning disable IDE0130
namespace Content.Client.Light;

public sealed partial class SunShadowOverlay
{
    // Clyde cannot split an oversized DrawPrimitives call. Stay below its fixed vertex and index
    // buffers (65,532 vertices and at least 81,915 indices), including on primitive-restart devices.
    private const int MaxShadowBatchVertices = 16_384;
    private const int MaxShadowBatchIndices = 49_152;

    private static readonly ProtoId<ShaderPrototype> StencilClearShaderPrototype = "StencilClear";
    private static readonly ProtoId<ShaderPrototype> StencilMaskShaderPrototype = "StencilMask";
    private static readonly ProtoId<ShaderPrototype> UnroofedMixShaderPrototype = "StencilDraw";

    private readonly List<Entity<SunShadowComponent>> _sunShadows = new();
    private readonly List<WorldRect> _roofRects = new();
    private readonly List<Vector2> _shadowVertices = new(4096);
    private readonly List<ushort> _shadowIndices = new(6144);
    private readonly Vector2[] _shadowExtruded = new Vector2[PhysicsConstants.MaxPolygonVertices * 2];
    private readonly ShaderInstance _stencilClearShader;
    private readonly ShaderInstance _stencilMaskShader;
    private readonly ShaderInstance _stencilRestoreShader;
    private readonly ShaderInstance _unroofedMixShader;

    /// <summary>Discover active sunlight before allocating or rendering any viewport resources.</summary>
    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { DrawLight: true })
            return false;

        _grids.Clear();
        _map.FindGridsIntersecting(args.MapId,
            args.WorldBounds.Enlarged(SunShadowComponent.MaxLength),
            ref _grids);

        return GetSunShadows(args.MapUid).Count > 0;
    }

    /// <summary>Only allocate sunlight targets when the expanded viewport contains shadow casters.</summary>
    private bool TryPrepareSunShadowResources(
        IClydeViewport viewport,
        MapId mapId,
        Box2Rotated casterBounds,
        Vector2i targetSize,
        out (IRenderTexture Target, IRenderTexture BlurTarget) resources)
    {
        resources = default;
        _lookup.GetEntitiesIntersecting(mapId, casterBounds, _shadows);
        if (_shadows.Count == 0)
            return false;

        var cached = _resources.GetForViewport(viewport, static _ => new CachedResources());
        cached.EnsureSize(_clyde, targetSize);
        resources = (cached.Target, cached.BlurTarget);
        return true;
    }

    /// <summary>
    /// A map-wide sun is authoritative. Grid components remain a fallback for legacy maps that put
    /// sunlight on their terrain grid instead of the map entity.
    /// </summary>
    private List<Entity<SunShadowComponent>> GetSunShadows(EntityUid mapUid)
    {
        _sunShadows.Clear();

        if (_entManager.TryGetComponent(mapUid, out SunShadowComponent? mapSun))
        {
            if (mapSun.Direction != Vector2.Zero && mapSun.Alpha > 0f)
                _sunShadows.Add((mapUid, mapSun));
            return _sunShadows;
        }

        foreach (var grid in _grids)
        {
            if (_entManager.TryGetComponent(grid.Owner, out SunShadowComponent? gridSun) &&
                gridSun.Direction != Vector2.Zero && gridSun.Alpha > 0f)
                _sunShadows.Add((grid.Owner, gridSun));
        }

        return _sunShadows;
    }

    /// <summary>Batch extruded convex hulls in target coordinates instead of submitting each caster separately.</summary>
    private void DrawSunShadowPolygons(DrawingHandleWorld handle, Matrix3x2 worldToTarget, Vector2 direction)
    {
        var extruded = _shadowExtruded;
        _shadowVertices.Clear();
        _shadowIndices.Clear();
        handle.SetTransform(Matrix3x2.Identity);
        handle.UseShader(null);

        foreach (var ent in _shadows)
        {
            var xform = _entManager.GetComponent<TransformComponent>(ent);
            var (position, rotation) = _xformSys.GetWorldPositionRotation(xform);
            var localToTarget = Matrix3x2.CreateTranslation(position) * worldToTarget;
            var count = ent.Comp.Points.Length;
            for (var i = 0; i < count; i++)
            {
                extruded[i] = rotation.RotateVec(ent.Comp.Points[i]);
                extruded[count + i] = extruded[i] + direction;
            }

            var hull = PhysicsHull.ComputePoints(extruded, count * 2);
            if (hull.Length < 3)
                continue;

            if (_shadowVertices.Count + hull.Length > MaxShadowBatchVertices ||
                _shadowIndices.Count + (hull.Length - 2) * 3 > MaxShadowBatchIndices)
                FlushSunShadowPolygons(handle);

            var start = _shadowVertices.Count;
            foreach (var vertex in hull)
                _shadowVertices.Add(Vector2.Transform(vertex, localToTarget));

            for (var i = 1; i < hull.Length - 1; i++)
            {
                _shadowIndices.Add((ushort) start);
                _shadowIndices.Add((ushort) (start + i));
                _shadowIndices.Add((ushort) (start + i + 1));
            }
        }

        FlushSunShadowPolygons(handle);
    }

    private void FlushSunShadowPolygons(DrawingHandleWorld handle)
    {
        if (_shadowVertices.Count == 0)
            return;

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList,
            CollectionsMarshal.AsSpan(_shadowIndices), CollectionsMarshal.AsSpan(_shadowVertices), Color.White);
        _shadowVertices.Clear();
        _shadowIndices.Clear();
    }

    /// <summary>
    /// Marks roofed pixels in the light target's stencil buffer. <see cref="UnroofedMixShaderPrototype"/>
    /// then applies the already-blurred shadow texture only where the stencil remains clear.
    /// </summary>
    private void PrepareSunShadowRoofStencil(
        DrawingHandleWorld worldHandle,
        Matrix3x2 worldToTarget,
        Box2Rotated worldBounds)
    {
        // This target may have stencil data from an earlier render pass. Clear only the viewport
        // footprint; the shader writes transparent pixels, leaving the light color untouched.
        worldHandle.SetTransform(worldToTarget);
        worldHandle.UseShader(_stencilClearShader);
        worldHandle.DrawRect(worldBounds.CalcBoundingBox(), Color.White);

        worldHandle.UseShader(_stencilMaskShader);

        foreach (var grid in _grids)
        {
            var hasImplicitRoof = _entManager.HasComponent<ImplicitRoofComponent>(grid.Owner);
            _entManager.TryGetComponent(grid.Owner, out RoofComponent? roof);

            if (!hasImplicitRoof && roof == null)
                continue;

            var gridToTarget = Matrix3x2.Multiply(_xformSys.GetWorldMatrix(grid.Owner), worldToTarget);
            worldHandle.SetTransform(gridToTarget);

            var tiles = _map.GetTilesEnumerator(grid.Owner, grid, worldBounds);
            var checkEntities = false;

            if (!hasImplicitRoof && roof != null)
            {
                var localBounds = _xformSys.GetInvWorldMatrix(grid.Owner)
                    .TransformBox(worldBounds.CalcBoundingBox())
                    .Enlarged(grid.Comp.TileSize);
                checkEntities = _roof.HasRoofEntities(grid.Owner, localBounds);
            }

            _roofRects.Clear();

            while (tiles.MoveNext(out var tile))
            {
                if (!hasImplicitRoof &&
                    roof != null &&
                    _roof.GetColor((grid.Owner, grid.Comp, roof), tile.GridIndices, checkEntities) == null)
                {
                    continue;
                }

                _roofRects.Add(new WorldRect(_lookup.GetLocalBounds(tile, grid.Comp.TileSize), Color.White));
            }

            worldHandle.DrawRectsUnmodulated(CollectionsMarshal.AsSpan(_roofRects));
        }
    }

    /// <summary>
    /// BeforeLighting overlays share the light target's stencil attachment with the engine light
    /// pass. Point lights expect untouched pixels to contain 0xFF, so restore that invariant after
    /// using the attachment as a temporary roof mask.
    /// </summary>
    private void RestoreLightStencil(
        DrawingHandleWorld worldHandle,
        Matrix3x2 worldToTarget,
        Box2Rotated worldBounds)
    {
        worldHandle.SetTransform(worldToTarget);
        worldHandle.UseShader(_stencilRestoreShader);
        worldHandle.DrawRect(worldBounds.CalcBoundingBox(), Color.White);
    }

    internal sealed partial class CachedResources
    {
        /// <summary>Reuse stable targets and release both old GPU buffers when a cropped viewport resizes.</summary>
        [MemberNotNull(nameof(Target), nameof(BlurTarget))]
        public void EnsureSize(IClyde clyde, Vector2i size)
        {
            if (Target?.Size != size)
            {
                Target?.Dispose();
                Target = clyde.CreateRenderTarget(size,
                    new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                    name: "sun-shadow-target");
            }

            if (BlurTarget?.Size != size)
            {
                BlurTarget?.Dispose();
                BlurTarget = clyde.CreateRenderTarget(size,
                    new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
                    name: "sun-shadow-blur");
            }
        }
    }
}
