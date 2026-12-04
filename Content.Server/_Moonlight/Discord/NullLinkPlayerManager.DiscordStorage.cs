using System.Threading;
using System.Threading.Tasks;
using Content.Server._Moonlight.Discord;
using Content.Server._NullLink.Helpers;
using Robust.Shared.ContentPack;
using Robust.Shared.Network;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server._NullLink.PlayerData;

public sealed partial class NullLinkPlayerManager
{
    [Dependency] private IResourceManager _resources = default!;

    // On Windows a reader can prevent replacing the destination file.
    private readonly SemaphoreSlim _discordLinkLock = new(1);

    public async Task<bool> TryLinkPlayerDiscordAsync(NetUserId userId, ulong discordId, IEnumerable<ulong>? roles = null)
    {
        if (discordId == 0 || (!_playerById.ContainsKey(userId) && await _dbManager.GetPlayerRecordByUserId(userId) == null))
            return false;

        await _discordLinkLock.WaitAsync();
        try
        {
            var link = new DiscordLinkStore.Link(discordId);
            await DiscordLinkStore.WriteAsync(_resources.UserData, userId.UserId, link);
            if (_playerById.TryGetValue(userId, out var playerData))
                ApplyLocalDiscordLink(playerData, discordId, roles);

            return true;
        }
        finally
        {
            _discordLinkLock.Release();
        }
    }

    private void RestoreDiscordLink(PlayerData playerData)
    {
        RestoreDiscordLinkAsync(playerData)
            .FireAndForget(error => _sawmill.Error($"Discord link check failed for {playerData.Session.UserId}: {error}"));
    }

    private async Task RestoreDiscordLinkAsync(PlayerData playerData)
    {
        var session = playerData.Session;
        await _discordLinkLock.WaitAsync();
        try
        {
            var link = await DiscordLinkStore.ReadAsync(_resources.UserData, session.UserId.UserId);
            if (!_playerById.TryGetValue(session.UserId, out var current) || current != playerData)
                return;

            if (link is { DiscordId: not 0 })
            {
                playerData.LocalDiscordId = link.DiscordId;
                if (playerData.DiscordId == 0)
                    playerData.DiscordId = link.DiscordId;

                return;
            }
        }
        finally
        {
            _discordLinkLock.Release();
        }

        CheckDiscordLink(session);
    }

    private void ApplyLocalDiscordLink(PlayerData playerData, ulong discordId, IEnumerable<ulong>? roles)
    {
        var previousLocalDiscordId = playerData.LocalDiscordId;
        playerData.LocalDiscordId = discordId;
        // A Discord account reported by the NullLink cluster takes precedence over a local link.
        if (playerData.DiscordId != 0 && playerData.DiscordId != previousLocalDiscordId)
            return;

        var accountChanged = playerData.DiscordId != discordId;
        playerData.DiscordId = discordId;
        if (roles != null || accountChanged)
        {
            playerData.Roles = roles == null ? [] : [.. roles];
            MentorCheck(playerData.Session.UserId, playerData);
            AdminCheck(playerData.Session.UserId, playerData);
        }

        RebuildTitle(playerData.Session, playerData);
        SendPlayerRoles(playerData.Session, playerData.Roles);
    }
}
