using Content.Server.Antag;
using Content.Server.Chat.Systems;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.GameTicking.Rules.Components;
using Content.Server.Station.Systems;
using Content.Shared.GameTicking.Components;

namespace Content.Server._Moonlight.PMC;

public sealed partial class PMCAutoAnnouncementSystem : GameRuleSystem<PMCAutoAnnouncementComponent>
{
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private StationSystem _station = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PMCAutoAnnouncementComponent, AfterAntagEntitySelectedEvent>(OnOperativeSpawned);
    }

    private void OnOperativeSpawned(Entity<PMCAutoAnnouncementComponent> ent, ref AfterAntagEntitySelectedEvent args)
        => ent.Comp.AnnounceAt ??= Timing.CurTime + ent.Comp.Delay;

    protected override void ActiveTick(EntityUid uid, PMCAutoAnnouncementComponent announcement, GameRuleComponent gameRule, float frameTime)
    {
        if (GameTicker.RunLevel != GameRunLevel.InRound ||
            announcement.AnnounceAt is not { } announceAt || Timing.CurTime < announceAt)
        {
            return;
        }

        RemCompDeferred(uid, announcement);

        var station = CompOrNull<NukeopsRuleComponent>(uid)?.TargetStation;
        if (station is not { Valid: true } target || TerminatingOrDeleted(target))
            station = _station.GetStations().Find(candidate => !TerminatingOrDeleted(candidate));

        var stationName = station is { Valid: true } stationUid
            ? Name(stationUid)
            : Loc.GetString("pmc-announcement-station");

        _chat.DispatchGlobalAnnouncement(
            Loc.GetString(announcement.Message, ("station", stationName)),
            sender: Loc.GetString(announcement.Sender),
            colorOverride: announcement.Color);
    }
}
