using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes; // Moonlight-Add
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Starlight.Localization;

[TestFixture]
public sealed class PluralizationTests : GameTest
{
    [Test]
    [TestCase(3, "cow", "There were 3 cows.")]
    [TestCase(3, "thief", "There were 3 thieves.")]
    [TestCase(3, "carp", "There were 3 carp.")]
    [RunOnSide(Side.Server)] // Moonlight-Add
    public void EORPluralizationTest(int count, string antag, string expected) // Moonlight-Edit
    {
        var pair = Pair;
        var server = pair.Server;

        var locMan = server.ResolveDependency<ILocalizationManager>();

        using var culture = new TestCulture(locMan, "en-US"); // Moonlight-Add
        var result = locMan.GetString("objectives-round-end-result", ("count", count), ("agent", antag));

        Assert.That(result, Is.EqualTo(expected));
    }
}
