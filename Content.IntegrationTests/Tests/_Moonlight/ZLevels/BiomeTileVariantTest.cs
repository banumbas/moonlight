using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.Parallax;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Parallax.Biomes.Layers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class BiomeTileVariantTest : GameTest
{
    private readonly ProtoId<BiomeTemplatePrototype> _variantLayers = "MoonlightTileVariantsTest";

    [TestPrototypes]
    private const string Prototypes = """
        - type: tile
          parent: MoonlightDunes
          id: MoonlightWeightedDunesTest
          placementVariants: [0, 0, 1, 0]
          editorHidden: true

        - type: biomeTemplate
          id: MoonlightTileVariantsTest
          layers:
          - !type:BiomeTileLayer
            threshold: -1
            tile: MoonlightMycelium
          - !type:BiomeTileLayer
            threshold: -1
            tile: MoonlightGrass
            variants: [1, 4]
          - !type:BiomeTileLayer
            threshold: -1
            tile: MoonlightWeightedDunesTest
        """;

    public override PoolSettings PoolSettings => PsDisconnected;

    [TestCase("MoonlightMycelium")]
    [TestCase("MoonlightGrass")]
    [TestCase("MoonlightWeightedDunesTest")]
    public async Task GeneratedFramesAreStableAndLeaveFlagsClear(string tileId)
    {
        await Server.WaitAssertion(() =>
        {
            var biomes = Server.EntMan.System<BiomeSystem>();
            var definition = Server.ProtoMan.Index<ContentTileDefinition>(tileId);
            var layer = Server.ProtoMan.Index(_variantLayers).Layers.OfType<BiomeTileLayer>()
                .Single(candidate => candidate.Tile == tileId);
            var layers = new List<IBiomeLayer> { layer };
            var expected = layer.Variants ?? Enumerable.Range(0, definition.PlacementVariants.Length)
                .Where(i => definition.PlacementVariants[i] > 0)
                .Select(i => (byte) i)
                .ToList();
            var frames = new HashSet<byte>();
            for (var x = -8; x < 8; x++)
            for (var y = -8; y < 8; y++)
            {
                var cell = new Vector2i(x, y);
                Assert.That(biomes.TryGetTile(cell, layers, 0, (Entity<MapGridComponent>?) null, out var tile));
                var frame = tile.Value;
                Assert.That(frame.TypeId, Is.EqualTo(definition.TileId));
                Assert.That(frame.Flags, Is.Zero);
                Assert.That(frame.Variant, Is.LessThan(definition.Variants));
                frames.Add(frame.Variant);
                biomes.TryGetBiomeTile(cell, layers, 0, (Entity<MapGridComponent>?) null, out var predicted);
                Assert.That(predicted, Is.EqualTo(frame));
            }

            Assert.That(frames, Is.EquivalentTo(expected));
        });
    }
}
