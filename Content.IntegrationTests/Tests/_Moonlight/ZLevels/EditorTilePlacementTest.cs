using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Sandbox;
using Content.Shared.Maps;
using Robust.Server.Placement;
using Robust.Shared;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Network.Messages;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class EditorTilePlacementTest : GameTest
{
    [Test]
    [EnsureCVar(Side.Server, typeof(CVars), nameof(CVars.GridSplitting), true)]
    public async Task EditorUsesWeightedVariantsForNewGridsAndBrushCells()
    {
        var em = Server.EntMan;
        var map = em.System<SharedMapSystem>();
        var sandbox = em.System<SandboxSystem>();
        var placement = Server.ResolveDependency<IPlacementManager>();
        var definitions = Server.ResolveDependency<ITileDefinitionManager>();
        var session = ServerSession!;
        EntityUid mapUid = default;
        EntityUid? previousPlayer = null;
        var sandboxWasEnabled = false;

        try
        {
            await Server.WaitAssertion(() =>
            {
                sandboxWasEnabled = sandbox.IsSandboxEnabled;
                previousPlayer = session.AttachedEntity;
                sandbox.IsSandboxEnabled = true;
                mapUid = map.CreateMap(out var mapId);
                var origin = new EntityCoordinates(mapUid, Vector2.Zero);
                Server.PlayerMan.SetAttachedEntity(session, em.SpawnAttachedTo(null, origin));

                var first = new EntityCoordinates(mapUid, new Vector2(4.5f, 4.5f));
                var slats = (ContentTileDefinition) definitions["FloorSteelSlatsContinuous"];
                var originalWeights = slats.PlacementVariants;
                PaintMirroredSlats(first);

                Assert.That(map.TryFindGridAt(mapId, first.Position, out var gridUid, out var grid), Is.True);
                var tile = map.GetTileRef(gridUid, grid!, first).Tile;
                Assert.That(tile, Is.EqualTo(new Tile(slats.TileId, variant: 2, rotationMirroring: 5)));

                var dunes = definitions["MoonlightDunes"];
                var gridEntity = new Entity<MapGridComponent>(gridUid, grid!);
                var frames = new HashSet<byte>();
                for (var x = 1; x <= 32; x++)
                {
                    var indices = new Vector2i(x, 0);
                    var coordinates = map.GridTileToLocal(gridUid, grid!, indices);
                    Paint(coordinates, dunes.TileId);

                    var placed = map.GetTileRef(gridEntity, indices).Tile;
                    Assert.That(placed.TypeId, Is.EqualTo(dunes.TileId));
                    Assert.That(placed.Variant, Is.LessThan(dunes.Variants));
                    frames.Add(placed.Variant);

                    Paint(coordinates, dunes.TileId);
                    Assert.That(map.GetTileRef(gridEntity, indices).Tile, Is.EqualTo(placed));
                }

                Assert.That(frames, Has.Count.GreaterThan(1));
                Paint(first, 0);
                Assert.That(map.GetTileRef(gridUid, grid!, first).Tile.IsEmpty, Is.True);

                // A disconnected brush cell splits off before the placement event is raised.
                var isolated = map.GridTileToLocal(gridUid, grid!, new Vector2i(33, 1));
                var position = em.System<SharedTransformSystem>().ToMapCoordinates(isolated);
                PaintMirroredSlats(isolated);

                Assert.That(map.TryFindGridAt(position, out var fragment, out var split), Is.True);
                Assert.That(fragment, Is.Not.EqualTo(gridUid));
                Assert.That(map.GetTileRef(fragment, split!, isolated).Tile, Is.EqualTo(tile));

                void PaintMirroredSlats(EntityCoordinates coordinates)
                {
                    try
                    {
                        slats.PlacementVariants = [0, 0, 1, 0];
                        Paint(coordinates, slats.TileId, mirrored: true);
                    }
                    finally
                    {
                        slats.PlacementVariants = originalWeights;
                    }
                }
            });
        }
        finally
        {
            await Server.WaitPost(() =>
            {
                sandbox.IsSandboxEnabled = sandboxWasEnabled;
                Server.PlayerMan.SetAttachedEntity(session, previousPlayer);
                if (mapUid.IsValid())
                    em.DeleteEntity(mapUid);
            });
        }

        void Paint(EntityCoordinates coordinates, int tileType, bool mirrored = false)
        {
            placement.HandleNetMessage(new MsgPlacement
            {
                MsgChannel = session.Channel,
                PlaceType = PlacementManagerMessage.RequestPlacement,
                Align = "AlignTileAny",
                IsTile = true,
                TileType = tileType,
                NetCoordinates = em.GetNetCoordinates(coordinates),
                DirRcv = Direction.East,
                Mirrored = mirrored,
            });
        }
    }
}
