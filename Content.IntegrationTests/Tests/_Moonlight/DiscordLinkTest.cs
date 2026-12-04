using System.Linq;
using System.Net;
using Content.IntegrationTests.Fixtures;
using Content.Server._NullLink.PlayerData;
using Content.Server.Database;
using Robust.Server.Player;
using Robust.Shared.Network;

namespace Content.IntegrationTests.Tests._Moonlight;

[TestFixture]
public sealed class DiscordLinkTest : GameTest
{
    public override PoolSettings PoolSettings => new() { Destructive = true, Connected = true };

    [Test]
    public async Task OfflineLinkRestoresIdentityWithoutCachedRoles()
    {
        const ulong discordId = 1550507949720338462;
        ulong[] roles = [1530427370492788818];
        var server = Pair.Server;
        var client = Pair.Client;
        var playerManager = server.ResolveDependency<IPlayerManager>();
        var linkManager = server.ResolveDependency<INullLinkPlayerManager>();
        var db = server.ResolveDependency<IServerDbManager>();
        var net = client.ResolveDependency<IClientNetManager>();
        var userId = default(NetUserId);
        var name = string.Empty;
        Task seed = Task.CompletedTask;
        await server.WaitPost(() =>
        {
            var session = playerManager.Sessions.Single();
            userId = session.UserId;
            name = session.Name;
            seed = db.UpdatePlayerRecordAsync(userId, name, IPAddress.Loopback, null);
        });
        await seed;

        await client.WaitPost(() => net.ClientDisconnect("Testing Discord link"));
        await Pair.RunTicksSync(20); // Let the server remove the disconnected session.
        await server.WaitAssertion(() => Assert.That(linkManager.TryGetPlayerData(userId, out _), Is.False));

        Task<bool> link = null!;
        await server.WaitPost(() => { link = linkManager.TryLinkPlayerDiscordAsync(userId, discordId, roles); });
        Assert.That(await link, Is.True);

        client.SetConnectTarget(server);
        await client.WaitPost(() => net.ClientConnect(null!, 0, name));
        await Pair.RunTicksSync(20); // Let the handshake and restore hook complete.
        await server.WaitAssertion(() =>
        {
            Assert.That(linkManager.TryGetPlayerData(userId, out var data), Is.True);
            Assert.That(data?.DiscordId, Is.EqualTo(discordId));
            Assert.That(data?.Roles, Is.Empty);
        });
    }
}
