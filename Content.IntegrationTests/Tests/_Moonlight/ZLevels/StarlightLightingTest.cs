using Content.Client._Moonlight.Light;
using Content.IntegrationTests.Fixtures;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared.Light.Components;
using Content.Shared.Parallax.Biomes;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class StarlightLightingTest : GameTest
{
    [Test]
    public async Task PlanetaryMapsDoNotTreatOpeningsAsSpace()
    {
        var entities = Client.EntMan;
        var maps = entities.System<SharedMapSystem>();
        EntityUid station = default;
        EntityUid zLevel = default;
        EntityUid biome = default;
        EntityUid planet = default;

        try
        {
            await Client.WaitPost(() =>
            {
                station = maps.CreateMap(runMapInit: false);
                zLevel = maps.CreateMap(runMapInit: false);
                biome = maps.CreateMap(runMapInit: false);
                planet = maps.CreateMap(runMapInit: false);
                entities.AddComponent<MoonlightZMapComponent>(zLevel);
                entities.AddComponent<BiomeComponent>(biome);
                entities.AddComponent<LightCycleComponent>(planet);
                entities.AddComponent<SunShadowComponent>(planet);
            });

            await Client.WaitAssertion(() =>
            {
                using var scope = Assert.EnterMultipleScope();
                Assert.That(MoonlightLighting.AllowsSpaceLighting(entities, station), Is.True);
                Assert.That(MoonlightLighting.AllowsSpaceLighting(entities, zLevel), Is.False);
                Assert.That(MoonlightLighting.AllowsSpaceLighting(entities, biome), Is.False);
                Assert.That(MoonlightLighting.AllowsSpaceLighting(entities, planet), Is.False);
            });
        }
        finally
        {
            await Client.WaitPost(() =>
            {
                entities.DeleteEntity(station);
                entities.DeleteEntity(zLevel);
                entities.DeleteEntity(biome);
                entities.DeleteEntity(planet);
            });
        }
    }

    [Test]
    public async Task LightDependentEffectsOnlySampleASingleMapsColorBuffer()
    {
        var clyde = Client.ResolveDependency<IClyde>();
        await Client.WaitAssertion(() =>
        {
            using var viewport = clyde.CreateViewport(new Vector2i(16, 16));
            viewport.ClearColor = Color.Black;
            Assert.That(MoonlightLighting.HasSingleMapColor(viewport), Is.True);

            viewport.ClearColor = null;
            Assert.That(MoonlightLighting.HasSingleMapColor(viewport), Is.False);

            viewport.ClearColor = Color.Transparent;
            Assert.That(MoonlightLighting.HasSingleMapColor(viewport), Is.True);
        });
    }
}
