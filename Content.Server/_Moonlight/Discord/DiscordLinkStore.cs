using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Server._Moonlight.Discord;

internal static class DiscordLinkStore
{
    internal sealed record Link(ulong DiscordId);

    private static readonly ResPath LinkDirectory = new("/discord-links");

    public static async Task<Link?> ReadAsync(IWritableDirProvider data, Guid userId)
    {
        var path = LinkDirectory / $"{userId:D}.json";
        if (!data.Exists(path))
            return null;

        using var stream = data.OpenRead(path);
        return data.RootDir == null
            ? JsonSerializer.Deserialize<Link>(stream)
            : await JsonSerializer.DeserializeAsync<Link>(stream).ConfigureAwait(false);
    }

    public static async Task WriteAsync(IWritableDirProvider data, Guid userId, Link link)
    {
        var path = LinkDirectory / $"{userId:D}.json";
        data.CreateDir(LinkDirectory);
        if (data.RootDir is { } root)
        {
            await WriteFileAsync(Path.Combine(root, path.ToRelativeSystemPath()), link).ConfigureAwait(false);
            return;
        }

        using var stream = data.OpenWrite(path);
        JsonSerializer.Serialize(stream, link);
    }

    internal static async Task WriteFileAsync(string path, Link link)
    {
        var tempPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, useAsync: true))
                await JsonSerializer.SerializeAsync(stream, link).ConfigureAwait(false);

            File.Move(tempPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(tempPath);
        }
    }
}
