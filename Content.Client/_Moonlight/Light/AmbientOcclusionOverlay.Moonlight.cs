using Content.Client._Moonlight.ZLevels.Core;
using Content.Shared.CCVar;
using Robust.Client.Graphics;
using Robust.Shared.ComponentTrees;
using Robust.Shared.Physics;

// Namespace does not match folder structure: this extends the upstream overlay.
#pragma warning disable IDE0130
namespace Content.Client.Light;

public sealed partial class AmbientOcclusionOverlay
{
    // Clyde does not split DrawPrimitives calls. Stay below both of its fixed buffer capacities
    // (65,532 vertices and at least 81,915 indices), including with primitive restart enabled.
    private const int MaxAoBatchVertices = 16_384;
    private const int MaxAoBatchIndices = 49_152;

    private readonly List<ComponentTreeEntry<OccluderComponent>> _visibleOccluders = new();

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        _visibleOccluders.Clear();
        if (args.Viewport.Eye is IMoonlightZLevelRenderQuality { DrawAmbientOcclusion: false })
            return false;

        // Collect once before allocating targets. Empty terrain needs no AO render/blur/stencil passes.
        var distance = _cfgManager.GetCVar(CCVars.AmbientOcclusionDistance);
        var bounds = args.WorldBounds.Enlarged(GetBlurMargin(args.Viewport, distance));
        var occluders = _visibleOccluders;
        _occluders.QueryAabb(ref occluders,
            static (ref List<ComponentTreeEntry<OccluderComponent>> entries, in ComponentTreeEntry<OccluderComponent> entry) =>
            {
                if (entry.Component.Enabled && entry.Component.Polygon.Length >= 3)
                    entries.Add(entry);

                return true;
            }, args.MapId, bounds);

        return occluders.Count > 0;
    }

    private void DrawMoonlightAmbientOcclusionPolygons(ref AmbientOcclusionQueryState state)
    {
        foreach (var entry in _visibleOccluders)
            AppendAmbientOcclusionPolygon(entry, ref state);

        // Do not retain entity/component references between rendered viewports.
        _visibleOccluders.Clear();
    }

    private bool MoonlightAmbientOcclusionBatchIsFull(int polygonVertices)
    {
        return _aoVertices.Count + polygonVertices > MaxAoBatchVertices ||
               _aoIndices.Count + (polygonVertices - 2) * 3 > MaxAoBatchIndices;
    }
}
