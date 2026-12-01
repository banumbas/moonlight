using System.Linq;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes; // Moonlight-Add
using Content.Server.GameTicking;
using Content.Shared.CCVar;
using Content.Shared._Moonlight.CCVar; // Moonlight-Add
using Content.Shared._Starlight.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests.GameRules;

[TestFixture]
[EnsureCVar(Side.Server, typeof(MoonlightCCVars), nameof(MoonlightCCVars.DisableShuttleEvents), false)] // Moonlight-Add
public sealed class StartEndGameRulesTest : GameTest
{
    public override PoolSettings PoolSettings => new PoolSettings
    {
        Dirty = true,
        DummyTicker = false,
        Map = "MoonlightThalweg" // Moonlight-Edit
    };

    /// <summary>
    ///     Tests that all game rules can be added/started/ended at the same time without exceptions.
    /// </summary>
    [Test]
    public async Task TestAllConcurrent()
    {
        Server.CfgMan.SetCVar(StarlightCCVars.DisableLoadMapRule, false); // Starlight
        Server.CfgMan.SetCVar(CCVars.GameRoleTimers, false); // Starlight
        var pair = Pair;
        var server = pair.Server;
        await server.WaitIdleAsync();
        var gameTicker = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<GameTicker>();
        var cfg = server.ResolveDependency<IConfigurationManager>();
        Assert.That(cfg.GetCVar(CCVars.GridFill), Is.False);

        await server.WaitAssertion(() =>
        {
            var rules = gameTicker.GetAllGameRulePrototypes().ToList();
            rules.Sort((x, y) => string.Compare(x.ID, y.ID, StringComparison.Ordinal));

            // Start all rules
            foreach (var rule in rules)
            {
                gameTicker.StartGameRule(rule.ID);
            }
        });

        // Wait three ticks for any random update loops that might happen
        await server.WaitRunTicks(3);

        await server.WaitAssertion(() =>
        {
            // End all rules
            gameTicker.ClearGameRules();
            Assert.That(!gameTicker.GetAddedGameRules().Any());
        });
        Server.CfgMan.SetCVar(StarlightCCVars.DisableLoadMapRule, true); // Starlight
        Server.CfgMan.SetCVar(CCVars.GameRoleTimers, true); // Starlight
    }
}
