using System.Threading.Tasks;
using Content.Client._Starlight.Options.UI;
using Content.Client.Options.UI.Tabs;
using Content.IntegrationTests.Fixtures;
using Content.Shared._Moonlight.ZLevels.Core.EntitySystems;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

[TestFixture]
public sealed class GraphicsOptionsClientTest : GameTest
{
    public override PoolSettings PoolSettings => PsDisconnected;

    [Test]
    public async Task ZLevelControlsRetainTheirPlacementRangesAndConfiguredValues()
    {
        await Client.WaitAssertion(() =>
        {
            using var tab = new GraphicsTab();
            var configuration = Client.ResolveDependency<IConfigurationManager>();
            var lighting = tab.FindControl<OptionDropDown>("DropDownLightingQuality");
            var below = tab.FindControl<OptionSlider>("ZLevelsBelowSlider");
            var above = tab.FindControl<OptionSlider>("ZLevelsAboveSlider");

            Assert.Multiple(() =>
            {
                Assert.That(below.Parent, Is.SameAs(lighting.Parent));
                Assert.That(above.Parent, Is.SameAs(lighting.Parent));
                Assert.That(below.GetPositionInParent(), Is.EqualTo(lighting.GetPositionInParent() + 1));
                Assert.That(above.GetPositionInParent(), Is.EqualTo(lighting.GetPositionInParent() + 2));
                Assert.That(below.Slider.MinValue, Is.Zero);
                Assert.That(above.Slider.MinValue, Is.Zero);
                Assert.That(below.Slider.MaxValue, Is.EqualTo(MoonlightSharedZLevelsSystem.MaxZLevelsBelowRendering));
                Assert.That(above.Slider.MaxValue, Is.EqualTo(MoonlightSharedZLevelsSystem.MaxZLevelsAboveRendering));
                Assert.That(below.Slider.Value, Is.EqualTo(configuration.GetCVar(CCVars.MoonlightZLevelsRenderingLevelsBelow)));
                Assert.That(above.Slider.Value, Is.EqualTo(configuration.GetCVar(CCVars.MoonlightZLevelsRenderingLevelsAbove)));
            });
        });
    }
}
