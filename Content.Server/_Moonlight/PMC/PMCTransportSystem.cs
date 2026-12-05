using Content.Server.Doors.Systems;
using Content.Server.GameTicking;
using Content.Shared._Moonlight.PMC;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Doors.Components;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Popups;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Server._Moonlight.PMC;

public sealed partial class PMCTransportSystem : EntitySystem
{
    [Dependency] private AccessReaderSystem _accessReader = default!;
    [Dependency] private DoorSystem _door = default!;
    [Dependency] private GameTicker _ticker = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private EntityQuery<MoonlightZMapComponent> _zMapQuery = default!;

    private readonly Dictionary<EntityUid, ProtoId<PMCTransportPrototype>> _selections = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PMCTransportTabletComponent, AccessReaderConfigurationAttemptEvent>(OnTabletAccessEdit);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup);

        Subs.BuiEvents<PMCTransportTabletComponent>(PMCTransportUiKey.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnTabletOpened);
            subs.Event<PMCTransportSelectMessage>(OnTransportSelected);
        });
    }

    private void OnTabletAccessEdit(Entity<PMCTransportTabletComponent> ent, ref AccessReaderConfigurationAttemptEvent args)
        => args.Cancel();

    private void OnTabletOpened(Entity<PMCTransportTabletComponent> ent, ref BoundUIOpenedEvent args)
        => UpdateTablet(ent);

    private void OnTransportSelected(Entity<PMCTransportTabletComponent> ent, ref PMCTransportSelectMessage args)
    {
        if (!TrySelectTransport(ent, args.Actor, args.Transport))
            UpdateTablet(ent);
    }

    private void OnRoundRestartCleanup(RoundRestartCleanupEvent args)
        => _selections.Clear();

    private bool TrySelectTransport(Entity<PMCTransportTabletComponent> tablet, EntityUid user, ProtoId<PMCTransportPrototype> transport)
    {
        if (GetScope(Transform(tablet)) is not { } scope ||
            !CanSelectTransport(tablet, user, scope) ||
            !_prototype.TryIndex(transport, out var prototype))
            return false;

        var remaining = prototype.UnlockAfter - _ticker.RoundDuration();
        if (remaining > TimeSpan.Zero)
        {
            var seconds = (int) Math.Ceiling(remaining.TotalSeconds);
            var time = $"{seconds / 60}:{seconds % 60:00}";
            _popup.PopupEntity(Loc.GetString("pmc-transport-locked", ("time", time)), tablet, user);
            return false;
        }

        var gates = new List<Entity<DoorComponent>>();
        var query = EntityQueryEnumerator<PMCTransportGateComponent, TransformComponent, DoorComponent>();
        while (query.MoveNext(out var uid, out var gate, out var transform, out var door))
        {
            if (gate.Transport == transport && GetScope(transform) == scope)
                gates.Add((uid, door));
        }

        if (gates.Count == 0)
        {
            _popup.PopupEntity(Loc.GetString("pmc-transport-unavailable"), tablet, user);
            return false;
        }

        _selections.Add(scope, transport);
        foreach (var gate in gates)
        {
            // Open the bolted gates and leave the bolts engaged for the rest of the shift.
            if (gate.Comp.State is not (DoorState.Open or DoorState.Opening))
                _door.StartOpening(gate, gate.Comp, user);
        }

        var state = new PMCTransportUiState([], transport);
        var tablets = EntityQueryEnumerator<PMCTransportTabletComponent, TransformComponent>();
        while (tablets.MoveNext(out var uid, out _, out var transform))
        {
            if (_ui.IsUiOpen(uid, PMCTransportUiKey.Key) && GetScope(transform) == scope)
                _ui.SetUiState(uid, PMCTransportUiKey.Key, state);
        }

        return true;
    }

    private bool CanSelectTransport(Entity<PMCTransportTabletComponent> tablet, EntityUid user, EntityUid scope)
        => _ticker.RunLevel == GameRunLevel.InRound &&
           !_selections.ContainsKey(scope) &&
           _hands.IsHolding(user, tablet) &&
           TryComp<AccessReaderComponent>(tablet, out var reader) &&
           _accessReader.IsAllowed(user, tablet, reader);

    private void UpdateTablet(EntityUid tablet)
    {
        if (GetScope(Transform(tablet)) is not { } scope || _ticker.RunLevel != GameRunLevel.InRound)
        {
            _ui.SetUiState(tablet, PMCTransportUiKey.Key, new PMCTransportUiState([], null));
            return;
        }

        var state = _selections.TryGetValue(scope, out var selected)
            ? new PMCTransportUiState([], selected)
            : new PMCTransportUiState([.. GetAvailableTransports(scope)], null);
        _ui.SetUiState(tablet, PMCTransportUiKey.Key, state);
    }

    private HashSet<ProtoId<PMCTransportPrototype>> GetAvailableTransports(EntityUid scope)
    {
        var available = new HashSet<ProtoId<PMCTransportPrototype>>();
        var query = EntityQueryEnumerator<PMCTransportGateComponent, TransformComponent, DoorComponent>();
        while (query.MoveNext(out var gate, out var transform, out _))
        {
            if (GetScope(transform) == scope)
                available.Add(gate.Transport);
        }

        return available;
    }

    private EntityUid? GetScope(TransformComponent transform)
    {
        // The ground garages and the helipad share a Z-level network.
        if (_zMapQuery.TryComp(transform.MapUid, out var zMap) && zMap.NetworkUid != EntityUid.Invalid)
            return zMap.NetworkUid;

        return transform.MapUid;
    }
}
