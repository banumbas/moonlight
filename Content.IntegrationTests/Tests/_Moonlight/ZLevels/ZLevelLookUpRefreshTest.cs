using System;
using System.Collections.Generic;
using System.Numerics;
using Content.Client._Moonlight.ZLevels.Core;
using Content.IntegrationTests.Fixtures;
using Content.Server._Moonlight.ZLevels.Core;
using Content.Server.Parallax;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared.Actions;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class ZLevelLookUpRefreshTest : GameTest
{
    private static readonly ProtoId<BiomeTemplatePrototype> ShallowTerrain = "MoonlightUndergroundDirtStone";
    private static readonly ProtoId<BiomeTemplatePrototype> CaveTerrain = "MoonlightUndergroundCaves";
    private static readonly ProtoId<BiomeTemplatePrototype> MagmaTerrain = "MoonlightUndergroundMagma";

    public override PoolSettings PoolSettings => new() { Connected = true };

    [TestCase(-2)]
    [TestCase(-3)]
    public async Task NaturalShaftStaysVisibleAfterUpperChunkStreams(int depth)
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var biomes = em.System<BiomeSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var transform = em.System<SharedTransformSystem>();
        var actions = em.System<SharedActionsSystem>();
        var session = ServerSession!;
        var originalViewer = session.AttachedEntity;
        EntityUid network = default;
        NetEntity viewerNet = NetEntity.Invalid;
        NetEntity upperNet = NetEntity.Invalid;
        Vector2i opening = default;

        try
        {
            await Server.WaitPost(() =>
            {
                const int seed = 42;
                var upperMap = map.CreateMap(runMapInit: false);
                var lowerMap = map.CreateMap(runMapInit: false);
                biomes.EnsurePlanet(upperMap, Server.ProtoMan.Index(depth == -2 ? ShallowTerrain : CaveTerrain), seed);
                biomes.EnsurePlanet(lowerMap, Server.ProtoMan.Index(depth == -2 ? CaveTerrain : MagmaTerrain), seed);

                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [upperMap] = depth + 1,
                    [lowerMap] = depth,
                }), Is.True);
                map.InitializeMap(upperMap);
                map.InitializeMap(lowerMap);

                var upperBiome = em.GetComponent<BiomeComponent>(upperMap);
                var lowerBiome = em.GetComponent<BiomeComponent>(lowerMap);
                var upperGrid = em.GetComponent<MapGridComponent>(upperMap);
                var lowerGrid = em.GetComponent<MapGridComponent>(lowerMap);
                Vector2i? shaft = null;
                Vector2i borderingCell = default;
                Tile borderingTile = default;
                var offsets = new Vector2i[] { new(1, 0), new(-1, 0), new(0, 1), new(0, -1) };
                for (var x = 160; x < 288 && shaft == null; x++)
                for (var y = 160; y < 288 && shaft == null; y++)
                {
                    var tile = new Vector2i(x, y);
                    if (!biomes.TryGetTile(tile, upperBiome.Layers, seed, (Entity<MapGridComponent>?) null, out var upper) ||
                        !upper.Value.IsEmpty ||
                        !biomes.TryGetTile(tile, lowerBiome.Layers, seed, (Entity<MapGridComponent>?) null, out var lower) ||
                        lower.Value.IsEmpty ||
                        biomes.TryGetEntity(tile, lowerBiome.Layers, lower.Value, seed, (lowerMap, lowerGrid), out _))
                        continue;

                    var chunk = map.GridTileToChunkIndices(upperGrid, tile);
                    foreach (var offset in offsets)
                    {
                        var cell = tile + offset;
                        if (map.GridTileToChunkIndices(upperGrid, cell) != chunk ||
                            !biomes.TryGetTile(cell, upperBiome.Layers, seed, (Entity<MapGridComponent>?) null, out var neighbor) ||
                            neighbor.Value.IsEmpty)
                            continue;

                        shaft = tile;
                        borderingCell = cell;
                        borderingTile = neighbor.Value;
                        break;
                    }
                }

                Assert.That(shaft.HasValue, Is.True, "A natural shaft must open above solid, wall-free terrain.");
                var covered = new Vector2(borderingCell.X + 0.5f, borderingCell.Y + 0.5f);
                var viewer = em.SpawnAttachedTo(null, new EntityCoordinates(lowerMap, covered));
                Server.PlayerMan.SetAttachedEntity(session, viewer);
                var viewerComp = em.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                var action = actions.GetAction(viewerComp.ActionEntity);
                Assert.That(action, Is.Not.Null);
                actions.PerformAction(viewer, action!.Value);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.Zero, "The neighboring solid ceiling stays opaque.");

                opening = shaft!.Value;
                transform.SetWorldPosition(viewer, new Vector2(opening.X + 0.5f, opening.Y + 0.5f));
                Assert.That(upperBiome.LoadedChunks, Is.Empty);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.EqualTo(1), "An unstreamed natural shaft must permit looking up.");
                Assert.That(viewerComp.UpperEyes, Has.Count.EqualTo(1));

                map.SetTile(upperMap, upperGrid, borderingCell, borderingTile);
                viewerNet = em.GetNetEntity(viewer);
                upperNet = em.GetNetEntity(upperMap);
            });

            await Pair.RunTicksSync(10);
            await Pair.SyncTicks(targetDelta: 1);
            await Client.WaitAssertion(() =>
            {
                var viewer = CEntMan.GetEntity(viewerNet);
                var upper = CEntMan.GetEntity(upperNet);
                var clientMap = CEntMan.System<SharedMapSystem>();
                var clientZ = CEntMan.System<MoonlightClientZLevelsSystem>();
                var grid = CEntMan.GetComponent<MapGridComponent>(upper);
                Assert.That(clientMap.TryGetTileRef(upper, grid, opening, out var tile), Is.True,
                    "The test must exercise an empty tile in a chunk present on the client.");
                Assert.That(tile.Tile.IsEmpty, Is.True);
                Assert.That(clientZ.GetVisibleZLevelsAbove(viewer), Is.EqualTo(1),
                    "Streaming tiles around the shaft must not hide the upper level on the client.");
            });
        }
        finally
        {
            await Server.WaitPost(() => Server.PlayerMan.SetAttachedEntity(session, originalViewer));
            if (network != EntityUid.Invalid)
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }
        }
    }

    [Test]
    public async Task PredictedViewerCrossesTilesWithoutLosingLookUpAndStillStopsAtCeilings()
    {
        var map = SEntMan.System<SharedMapSystem>();
        var zLevels = SEntMan.System<MoonlightZLevelsSystem>();
        var actions = SEntMan.System<SharedActionsSystem>();
        var session = ServerSession!;
        var originalViewer = session.AttachedEntity;
        EntityUid network = default;
        var viewerNet = NetEntity.Invalid;

        try
        {
            await Server.WaitPost(() =>
            {
                var current = map.CreateMap();
                var upper = map.CreateMap();
                var upperGrid = map.CreateGridEntity(upper);
                upperGrid.Comp.CanSplit = false;
                var plating = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
                map.SetTile(upperGrid, new Vector2i(2, 0), plating);
                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [current] = 0,
                    [upper] = 1,
                }), Is.True);

                var viewer = SEntMan.SpawnEntity(null, new EntityCoordinates(current, new Vector2(0.5f, 0.5f)));
                Server.PlayerMan.SetAttachedEntity(session, viewer);
                var component = SEntMan.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                var action = actions.GetAction(component.ActionEntity);
                Assert.That(action, Is.Not.Null);
                actions.PerformAction(viewer, action!.Value);
                viewerNet = SEntMan.GetNetEntity(viewer);
            });
            await Pair.RunTicksSync(10);
            await Pair.SyncTicks(targetDelta: 1);

            await Client.WaitPost(() =>
            {
                var viewer = CEntMan.GetEntity(viewerNet);
                var component = CEntMan.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                var clientZ = CEntMan.System<MoonlightClientZLevelsSystem>();
                var transform = CEntMan.System<SharedTransformSystem>();
                Assert.That(component.VisibleZLevelsAboveTile, Is.EqualTo(Vector2i.Zero));
                Assert.That(clientZ.GetVisibleZLevelsAbove(viewer), Is.EqualTo(1));

                // Advance only the client, leaving the authoritative visibility tile behind.
                transform.SetWorldPosition(viewer, new Vector2(1.5f, 0.5f));
                Assert.That(component.VisibleZLevelsAboveTile, Is.EqualTo(Vector2i.Zero));
                Assert.That(clientZ.GetVisibleZLevelsAbove(viewer), Is.EqualTo(1));
                transform.SetWorldPosition(viewer, new Vector2(2.5f, 0.5f));
                Assert.That(clientZ.GetVisibleZLevelsAbove(viewer), Is.Zero, "A local opaque ceiling must still stop the view.");
                transform.SetWorldPosition(viewer, new Vector2(0.5f, 0.5f));
            });
        }
        finally
        {
            await Server.WaitPost(() => Server.PlayerMan.SetAttachedEntity(session, originalViewer));
            if (network != EntityUid.Invalid)
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }
        }
    }

    [Test]
    public async Task StationaryViewerRechecksMovingUpperGridAndChangedCeiling()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var transform = em.System<SharedTransformSystem>();
        var zLevels = em.System<MoonlightZLevelsSystem>();
        var actions = em.System<SharedActionsSystem>();
        var session = ServerSession!;
        var originalViewer = session.AttachedEntity;
        var refreshTicks = (int) Math.Ceiling(1.1d / Server.Timing.TickPeriod.TotalSeconds);
        EntityUid network = default;
        EntityUid viewer = default;
        Entity<MapGridComponent> upperGrid = default;
        Tile plating = default;

        try
        {
            await Server.WaitPost(() =>
            {
                var current = map.CreateMap(runMapInit: false);
                var upper = map.CreateMap(runMapInit: false);
                upperGrid = map.CreateGridEntity(upper);
                upperGrid.Comp.CanSplit = false;
                plating = new Tile(Server.ResolveDependency<ITileDefinitionManager>()["Plating"].TileId);
                map.SetTile(upperGrid, Vector2i.Zero, plating);
                map.SetTile(upperGrid, new Vector2i(0, 1), plating);

                var zNetwork = zLevels.CreateMapNetwork();
                network = zNetwork;
                Assert.That(zLevels.TryAddMapsIntoNetwork(zNetwork, new Dictionary<EntityUid, int>
                {
                    [current] = 0,
                    [upper] = 1,
                }), Is.True);
                map.InitializeMap(current);
                map.InitializeMap(upper);

                viewer = em.SpawnEntity(null, new EntityCoordinates(current, new Vector2(0.5f, 0.5f)));
                Server.PlayerMan.SetAttachedEntity(session, viewer);
                var viewerComp = em.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                var action = actions.GetAction(viewerComp.ActionEntity);
                Assert.That(action, Is.Not.Null);
                actions.PerformAction(viewer, action!.Value);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.Zero);
                Assert.That(viewerComp.UpperEyes, Is.Empty);

                transform.SetWorldPosition(upperGrid, new Vector2(2f, 0f));
            });

            await Server.WaitRunTicks(refreshTicks);
            await Server.WaitAssertion(() =>
            {
                var viewerComp = em.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.EqualTo(1));
                Assert.That(viewerComp.UpperEyes, Has.Count.EqualTo(1));
                Assert.That(transform.GetWorldPosition(viewer), Is.EqualTo(new Vector2(0.5f, 0.5f)));
            });

            await Server.WaitPost(() => transform.SetWorldPosition(upperGrid, Vector2.Zero));
            await Server.WaitRunTicks(refreshTicks);
            await Server.WaitAssertion(() =>
            {
                var viewerComp = em.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.Zero);
                Assert.That(viewerComp.UpperEyes, Is.Empty);
            });

            await Server.WaitPost(() => map.SetTile(upperGrid, Vector2i.Zero, Tile.Empty));
            await Server.WaitRunTicks(refreshTicks);
            await Server.WaitAssertion(() =>
            {
                var viewerComp = em.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.EqualTo(1));
                Assert.That(viewerComp.UpperEyes, Has.Count.EqualTo(1));
            });

            await Server.WaitPost(() => map.SetTile(upperGrid, Vector2i.Zero, plating));
            await Server.WaitRunTicks(refreshTicks);
            await Server.WaitAssertion(() =>
            {
                var viewerComp = em.GetComponent<MoonlightZLevelViewerComponent>(viewer);
                Assert.That(viewerComp.VisibleZLevelsAbove, Is.Zero);
                Assert.That(viewerComp.UpperEyes, Is.Empty);
            });
        }
        finally
        {
            await Server.WaitPost(() => Server.PlayerMan.SetAttachedEntity(session, originalViewer));
            if (network != EntityUid.Invalid)
            {
                await Server.WaitPost(() => zLevels.DeleteMapNetwork(network));
                await Server.WaitRunTicks(2);
            }
        }
    }
}
