/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Server._Moonlight.ZLevels.Lighting;
using Content.Shared._Moonlight.ZLevels.Roof;
using Robust.Shared.Map;

namespace Content.Server._Moonlight.ZLevels.Roof;

public sealed partial class MoonlightZLevelsRoofSystem : MoonlightSharedZLevelsRoofSystem
{
    [Dependency] private MoonlightPlanetaryLightingSystem _planetaryLighting = default!;

    private readonly HashSet<Vector2i> _roofMap = new();
    private readonly HashSet<Vector2i> _opaqueOnMapLevel = new();
    private readonly Dictionary<EntityUid, EntityUid> _planetaryGridMaps = new();
    private bool _recalculatingMapRoofs;

    public override void Initialize()
    {
        base.Initialize();

        InitializeTilePropagation();
        InitMaps();
        InitGrids();
    }

    public override void Shutdown()
    {
        Xform.OnGlobalMoveEvent -= OnMapGridMoved;
        base.Shutdown();
    }
}
