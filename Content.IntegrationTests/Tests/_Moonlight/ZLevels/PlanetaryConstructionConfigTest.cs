using Content.IntegrationTests.Fixtures;
using Content.Server._Moonlight.GameTicking;
using Content.Shared._Moonlight.CCVar;
using Content.Shared.Maps;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._Moonlight.ZLevels;

public sealed class PlanetaryConstructionConfigTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Connected = true, Destructive = true };

    [Test]
    public async Task ConnectedClientFollowsMapChangesAndExplicitServerSetting()
    {
        var flag = MoonlightCCVars.RestrictPlanetGridConstruction;
        var server = Server.ResolveDependency<IConfigurationManager>();
        var client = Client.ResolveDependency<IConfigurationManager>();
        var system = SEntMan.System<MoonlightMapCVarSystem>();

        await CheckRound("MoonlightThalweg", true);
        await CheckRound("Empty", false);
        await Server.WaitPost(() => server.SetCVar(flag, false));
        await CheckRound("MoonlightThalweg", false);

        async Task CheckRound(ProtoId<GameMapPrototype> map, bool expected)
        {
            await Server.WaitPost(() => system.ApplyMapDefaults(SProtoMan.Index(map)));
            await RunTicksSync(10);
            await RunUntilSynced();
            Assert.That(server.GetCVar(flag), Is.EqualTo(expected));
            Assert.That(client.GetCVar(flag), Is.EqualTo(expected));
        }
    }
}
