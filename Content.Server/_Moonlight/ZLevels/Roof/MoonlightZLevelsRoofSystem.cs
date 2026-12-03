/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Numerics;
using Content.Server._Moonlight.ZLevels.Lighting;
using Content.Server.Parallax;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server._Moonlight.ZLevels.Roof;

public sealed partial class MoonlightZLevelsRoofSystem : MoonlightSharedZLevelsRoofSystem
{
    [Dependency] private MoonlightPlanetaryLightingSystem _planetaryLighting = default!;
    [Dependency] private BiomeSystem _biomes = default!;
    [Dependency] private EntityQuery<BiomeComponent> _biomeQuery = default!;

    private readonly HashSet<Vector2i> _roofMap = new();
    private readonly HashSet<Vector2i> _opaqueOnMapLevel = new();
    private readonly List<(Entity<MapGridComponent> Grid, Matrix3x2 WorldToGrid)> _proceduralRoofGrids = new();
    private readonly Dictionary<EntityUid, EntityUid> _planetaryGridMaps = new();
    private bool _recalculatingMapRoofs;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<TileChangedEvent>(OnTileChanged, after: [typeof(BiomeSystem)]);
        InitMaps();
        InitGrids();
    }

    protected override bool UnloadedTileBlocksSunlight(Entity<MapGridComponent> grid, Vector2i tile) =>
        _biomes.TryGetMoonlightProceduralTile(grid, tile, out var predicted) &&
        !predicted.Value.IsEmpty && BlocksSunlight(predicted.Value);

    public override void Shutdown()
    {
        Xform.OnGlobalMoveEvent -= OnMapGridMoved;
        base.Shutdown();
    }
}
