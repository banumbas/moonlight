#nullable enable
using System.Collections.Generic;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Server.GameTicking.Presets;
using Content.Shared._Moonlight.CCVar;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Markdown.Sequence;
using Robust.Shared.Serialization.Markdown.Value;

namespace Content.IntegrationTests.Tests._Moonlight.GameRules;

internal static class NukeOpsTestSetup
{
    private const string NukeopsId = "Nukeops";
    private const string NukeopsPreset = $"""
        - type: gamePreset
          id: {NukeopsId}
          name: nukeops-title
          description: nukeops-description
          showInVote: false
          minPlayers: 20
          rules:
          - Nukeops
        """;

    public static async Task Configure(GameTest test)
    {
        await test.OverrideCVar(Side.Server, MoonlightCCVars.DisableShuttleEvents, false);
        await test.Server.WaitPost(() => ConfigurePrototypes(test.Server.ProtoMan));
    }

    private static void ConfigurePrototypes(IPrototypeManager prototypes)
    {
        // In production the nukeops alias selects PMC. Use the upstream preset ID on this server only.
        var changed = new Dictionary<Type, HashSet<string>>();
        if (!prototypes.HasIndex<GamePresetPrototype>(NukeopsId))
            prototypes.LoadString(NukeopsPreset, changed: changed);

        // Moonlight hides the upstream roles from character preferences.
        var roles = new SequenceDataNode();
        foreach (var role in new[] { "NukeopsCommander", "NukeopsMedic" })
        {
            if (prototypes.Index<AntagPrototype>(role).SetPreference)
                continue;

            Assert.That(prototypes.TryGetMapping<AntagPrototype>(role, out var mapping), Is.True);
            var definition = mapping!.Copy();
            definition["type"] = new ValueDataNode("antag");
            definition["setPreference"] = new ValueDataNode("true");
            roles.Add(definition);
        }

        if (roles.Count != 0)
            prototypes.LoadString(roles.ToString(), overwrite: true, changed: changed);
        prototypes.ReloadPrototypes(changed);
    }
}
