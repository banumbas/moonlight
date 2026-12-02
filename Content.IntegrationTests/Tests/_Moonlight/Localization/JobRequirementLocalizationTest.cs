using System.Collections.Generic;
using Content.IntegrationTests.Fixtures;
using Content.IntegrationTests.Fixtures.Attributes;
using Content.Shared.Localizations;
using Content.Shared.Players.PlayTimeTracking;
using Content.Shared.Roles;
using Robust.Shared.Localization;

namespace Content.IntegrationTests.Tests._Moonlight.Localization;

[TestFixture]
public sealed class JobRequirementLocalizationTest : GameTest
{
    [TestCase(1, false)]
    [TestCase(3, true)]
    [RunOnSide(Side.Server)]
    public void RussianPlaytimeReasonShowsCurrentAndRequiredHours(int playedHours, bool inverted)
    {
        using var culture = new TestCulture(Server.ResolveDependency<ILocalizationManager>(), "ru-RU");
        var played = TimeSpan.FromHours(playedHours);
        var required = TimeSpan.FromHours(2);
        var playTimes = new Dictionary<string, TimeSpan>
        {
            [PlayTimeTrackingShared.TrackerOverall] = played,
            ["JobStationEngineer"] = played,
        };
        JobRequirement[] requirements =
        [
            new OverallPlaytimeRequirement { Time = required, Inverted = inverted },
            new DepartmentTimeRequirement { Department = "Engineering", Time = required, Inverted = inverted },
            new RoleTimeRequirement { Role = "JobStationEngineer", Time = required, Inverted = inverted },
        ];

        foreach (var requirement in requirements)
        {
            Assert.That(requirement.Check(SEntMan, null, SProtoMan, null, playTimes, out var reason), Is.False);
            Assert.That(reason.ToString(), Does.StartWith("У вас наиграно ")
                .And.Contain(ContentLocalizationManager.FormatPlaytime(played))
                .And.Contain(ContentLocalizationManager.FormatPlaytime(required)), requirement.GetType().Name);
        }
    }
}
