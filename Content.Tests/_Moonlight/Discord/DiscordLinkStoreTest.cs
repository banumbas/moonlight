using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Content.Server._Moonlight.Discord;
using NUnit.Framework;

namespace Content.Tests._Moonlight.Discord;

[TestFixture]
public sealed class DiscordLinkStoreTest
{
    [Test]
    public async Task ReplacingLinkUpdatesFileOnDisk()
    {
        var directory = Directory.CreateTempSubdirectory("ss14-discord-");
        var path = Path.Combine(directory.FullName, "link.json");
        try
        {
            await DiscordLinkStore.WriteFileAsync(path, new DiscordLinkStore.Link(101));
            var previousLink = JsonSerializer.Deserialize<DiscordLinkStore.Link>(await File.ReadAllTextAsync(path));
            await DiscordLinkStore.WriteFileAsync(path, new DiscordLinkStore.Link(102));

            var currentLink = JsonSerializer.Deserialize<DiscordLinkStore.Link>(await File.ReadAllTextAsync(path));
            Assert.That(previousLink?.DiscordId, Is.EqualTo(101ul));
            Assert.That(currentLink?.DiscordId, Is.EqualTo(102ul));
            Assert.That(directory.EnumerateFiles().Select(file => file.Name), Is.EqualTo(new[] { "link.json" }));
        }
        finally
        {
            File.Delete(path);
            directory.Delete();
        }
    }
}
