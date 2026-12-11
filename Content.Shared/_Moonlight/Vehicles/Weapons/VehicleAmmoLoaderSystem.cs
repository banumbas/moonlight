using System;
using System.Collections.Generic;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.Hands;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Interaction.Events;
using Content.Shared.Popups;
using Content.Shared.UserInterface;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vehicles;

public sealed partial class VehicleAmmoLoaderSystem : EntitySystem
{
    [Dependency] private BulletBoxSystem _bulletBox = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private VehicleHardpointAmmoSystem _hardpointAmmo = default!;
    [Dependency] private ItemSlotsSystem _itemSlots = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedSolutionContainerSystem _solution = default!;
    [Dependency] private VehicleTopologySystem _topology = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;
    [Dependency] private MoonlightVehicleSystem _vehicle = default!;
    [Dependency] private VehicleWeaponsSystem _weapons = default!;

    private readonly Dictionary<EntityUid, HashSet<EntityUid>> _openLoadersByUser = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, InteractHandEvent>(OnInteractHand);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, ComponentShutdown>(OnLoaderShutdown);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, VehicleAmmoLoaderDoAfterEvent>(OnLoadDoAfter);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, BoundUIOpenedEvent>(OnUiOpened);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, BoundUIClosedEvent>(OnUiClosed);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, VehicleAmmoLoaderSelectMessage>(OnUiSelect);
        SubscribeLocalEvent<VehicleAmmoLoaderComponent, VehicleAmmoLoaderRequestStateMessage>(OnUiStateRequested);
        SubscribeLocalEvent<ActorComponent, DidEquipHandEvent>(OnHandItemChanged);
        SubscribeLocalEvent<ActorComponent, DidUnequipHandEvent>(OnHandItemChanged);
        SubscribeLocalEvent<VehicleHardpointAmmoComponent, VehicleAmmoChangedEvent>(OnVehicleAmmoChanged);
        SubscribeLocalEvent<VehicleFlamerTankComponent, SolutionChangedEvent>(OnFlamerFuelChanged);
        SubscribeLocalEvent<VehicleFlamerTankSlotsComponent, EntInsertedIntoContainerMessage>(OnFlamerTankInserted);
        SubscribeLocalEvent<VehicleFlamerTankSlotsComponent, EntRemovedFromContainerMessage>(OnFlamerTankRemoved);
        SubscribeLocalEvent<HardpointSlotsComponent, HardpointSlotsChangedEvent>(OnHardpointSlotsChanged);
        _hands.OnHandSetActive += OnActiveHandChanged;
    }

    public override void Shutdown()
    {
        _hands.OnHandSetActive -= OnActiveHandChanged;
        base.Shutdown();
    }

    private void OnInteractUsing(Entity<VehicleAmmoLoaderComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || _net.IsClient)
            return;

        var isBox = TryComp(args.Used, out BulletBoxComponent? _);
        var isFlamerTank = !isBox && IsHandheldFlamerTank(args.Used);
        if (!isBox && !isFlamerTank)
            return;

        args.Handled = TryOpenUi(ent, args.User);
    }

    private void OnInteractHand(Entity<VehicleAmmoLoaderComponent> ent, ref InteractHandEvent args)
    {
        if (args.Handled || _net.IsClient)
            return;

        if (!TryOpenUi(ent, args.User))
            return;

        args.Handled = true;
    }

    private bool TryOpenUi(Entity<VehicleAmmoLoaderComponent> ent, EntityUid user)
    {
        if (!TryComp(ent.Owner, out UserInterfaceComponent? uiComp) ||
            !_ui.HasUi(ent.Owner, VehicleAmmoLoaderUiKey.Key, uiComp))
        {
            return false;
        }

        if (!_vehicle.TryGetVehicleFromInterior(ent.Owner, out var vehicleUid) || vehicleUid == null)
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-vehicle"), ent, user);
            return false;
        }

        if (!TryComp(vehicleUid.Value, out HardpointSlotsComponent? hardpoints) ||
            !TryComp(vehicleUid.Value, out ItemSlotsComponent? itemSlots))
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), ent, user);
            return false;
        }

        return _ui.TryOpenUi(ent.Owner, VehicleAmmoLoaderUiKey.Key, user);
    }

    private void OnLoaderShutdown(Entity<VehicleAmmoLoaderComponent> ent, ref ComponentShutdown args)
    {
        var staleUsers = new List<EntityUid>();
        foreach (var (user, loaders) in _openLoadersByUser)
        {
            loaders.Remove(ent.Owner);
            if (loaders.Count == 0)
                staleUsers.Add(user);
        }

        foreach (var user in staleUsers)
            _openLoadersByUser.Remove(user);
    }

    private void OnLoadDoAfter(Entity<VehicleAmmoLoaderComponent> ent, ref VehicleAmmoLoaderDoAfterEvent args)
    {
        if (_net.IsClient || args.Cancelled || args.Handled || !args.SlotPath.IsValid)
            return;

        if (args.Action == VehicleAmmoLoaderSlotAction.Load)
        {
            if (args.Used is not { } used || !_hands.TryGetActiveItem(args.User, out var active) || active != used)
                return;

            if (TryComp(used, out BulletBoxComponent? box))
            {
                if (!TryGetLoadableAmmoProvider(ent, args.User, box, args.SlotPath, out _, out var gun, out var ammo, out var hardpointAmmo) ||
                    GetNetEntity(gun) != args.Provider)
                    return;

                DoLoadAmmoSlot(ent, args.User, (used, box), gun, ammo, hardpointAmmo, args.AmmoSlot);
            }
            else if (IsHandheldFlamerTank(used) &&
                     TryGetLoadableFlamerProvider(ent, args.User, args.SlotPath, out var loadingFlamer) &&
                     GetNetEntity(loadingFlamer.FlamerUid) == args.Provider)
            {
                DoLoadFlamerSlot(ent, args.User, used, loadingFlamer, args.AmmoSlot);
            }
        }
        else if (args.Action == VehicleAmmoLoaderSlotAction.Unload &&
                 TryGetLoadableFlamerProvider(ent, args.User, args.SlotPath, out var flamer, quiet: true))
        {
            if (GetNetEntity(flamer.FlamerUid) != args.Provider)
                return;

            DoUnloadFlamerSlot(ent, args.User, flamer, args.AmmoSlot);
        }
        else
        {
            if (!TryGetUnloadableAmmoProvider(ent, args.User, args.SlotPath, out _, out var gun, out var ammo, out var hardpointAmmo, out _) ||
                GetNetEntity(gun) != args.Provider)
                return;

            if (args.ExpectedAmmoType is not { } boxType ||
                _hardpointAmmo.GetAmmoBoxType((gun, hardpointAmmo), ammo, args.AmmoSlot) != boxType)
            {
                UpdateUi(ent, args.User);
                return;
            }

            if (args.Action == VehicleAmmoLoaderSlotAction.Chamber)
                _hardpointAmmo.TryChamberFromSlot((gun, hardpointAmmo), ammo, args.AmmoSlot);
            else if (args.Action == VehicleAmmoLoaderSlotAction.Unload)
                DoDirectUnloadAmmoSlot(ent, args.User, gun, ammo, hardpointAmmo, args.AmmoSlot, boxType);
        }

        args.Handled = true;
        UpdateUi(ent, args.User);
    }

    private void OnUiOpened(Entity<VehicleAmmoLoaderComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!_net.IsClient && Equals(args.UiKey, VehicleAmmoLoaderUiKey.Key))
            TrackOpenLoader(ent.Owner, args.Actor);
    }

    private void OnUiClosed(Entity<VehicleAmmoLoaderComponent> ent, ref BoundUIClosedEvent args)
    {
        if (!_net.IsClient && Equals(args.UiKey, VehicleAmmoLoaderUiKey.Key))
            UntrackOpenLoader(ent.Owner, args.Actor);
    }

    private void OnUiStateRequested(Entity<VehicleAmmoLoaderComponent> ent, ref VehicleAmmoLoaderRequestStateMessage args)
    {
        if (Equals(args.UiKey, VehicleAmmoLoaderUiKey.Key))
            UpdateUi(ent, args.Actor);
    }

    private void OnHandItemChanged(Entity<ActorComponent> ent, ref DidEquipHandEvent args)
    {
        UpdateOpenLoaderUis(args.User);
    }

    private void OnHandItemChanged(Entity<ActorComponent> ent, ref DidUnequipHandEvent args)
    {
        UpdateOpenLoaderUis(args.User);
    }

    private void OnActiveHandChanged(Entity<HandsComponent>? hands)
    {
        if (hands is { } user)
            UpdateOpenLoaderUis(user);
    }

    private void OnVehicleAmmoChanged(Entity<VehicleHardpointAmmoComponent> ent, ref VehicleAmmoChangedEvent args)
    {
        RefreshAmmoUis(ent);
    }

    private void OnFlamerFuelChanged(Entity<VehicleFlamerTankComponent> ent, ref SolutionChangedEvent args)
    {
        RefreshAmmoUis(ent);
    }

    private void OnFlamerTankInserted(Entity<VehicleFlamerTankSlotsComponent> ent, ref EntInsertedIntoContainerMessage args)
    {
        if (HasComp<VehicleFlamerTankComponent>(args.Entity))
            RefreshAmmoUis(ent);
    }

    private void OnFlamerTankRemoved(Entity<VehicleFlamerTankSlotsComponent> ent, ref EntRemovedFromContainerMessage args)
    {
        if (HasComp<VehicleFlamerTankComponent>(args.Entity))
            RefreshAmmoUis(ent);
    }

    private void RefreshAmmoUis(EntityUid provider)
    {
        if (_net.IsClient || !_topology.TryGetVehicle(provider, out var vehicle))
            return;

        UpdateOpenLoaderUisForVehicle(vehicle);
        _weapons.RefreshVehicleWeaponsUi(vehicle);
    }

    private void OnHardpointSlotsChanged(Entity<HardpointSlotsComponent> ent, ref HardpointSlotsChangedEvent args)
    {
        if (_net.IsClient)
            return;

        UpdateOpenLoaderUisForVehicle(args.Vehicle);
    }

    private void OnUiSelect(Entity<VehicleAmmoLoaderComponent> ent, ref VehicleAmmoLoaderSelectMessage args)
    {
        if (_net.IsClient || !args.SlotPath.IsValid || args.AmmoSlot < 0 ||
            !Equals(args.UiKey, VehicleAmmoLoaderUiKey.Key) ||
            !_ui.IsUiOpen(ent.Owner, VehicleAmmoLoaderUiKey.Key, args.Actor))
            return;

        switch (args.Action)
        {
            case VehicleAmmoLoaderSlotAction.Load:
                TryStartLoad(ent, args);
                break;
            case VehicleAmmoLoaderSlotAction.Unload:
            case VehicleAmmoLoaderSlotAction.Chamber:
                TryStartUnloadOrChamber(ent, args);
                break;
        }
    }

    private void TryStartLoad(Entity<VehicleAmmoLoaderComponent> ent, VehicleAmmoLoaderSelectMessage args)
    {
        var user = args.Actor;
        if (_hands.TryGetActiveItem(user, out var activeItem))
        {
            if (TryComp(activeItem, out BulletBoxComponent? box))
            {
                if (!TryGetLoadableAmmoProvider(ent, user, box, args.SlotPath, out _, out var gun, out var ammo, out var hardpointAmmo))
                    return;

                if (_hardpointAmmo.GetLoadAmount((gun, hardpointAmmo), ammo, args.AmmoSlot, box.BulletType, box.Amount) > 0)
                    StartAmmoAction(ent, args, gun, activeItem,
                        args.AmmoSlot == 0 ? hardpointAmmo.ChamberDelay : TimeSpan.Zero);
                else
                    UpdateUi(ent, user);

                return;
            }

            if (IsHandheldFlamerTank(activeItem.Value))
            {
                if (TryGetLoadableFlamerProvider(ent, user, args.SlotPath, out var flamer) &&
                    CanLoadFlamer(activeItem.Value, flamer, args.AmmoSlot))
                    StartAmmoAction(ent, args, flamer.FlamerUid, activeItem);

                return;
            }
        }

        _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-hold-ammo"), ent, user);
    }

    private void TryStartUnloadOrChamber(Entity<VehicleAmmoLoaderComponent> ent, VehicleAmmoLoaderSelectMessage args)
    {
        if (args.Action == VehicleAmmoLoaderSlotAction.Unload &&
            TryGetLoadableFlamerProvider(ent, args.Actor, args.SlotPath, out var flamer, quiet: true))
        {
            if (args.AmmoSlot <= flamer.ExtraSlots &&
                _itemSlots.GetItemOrNull(flamer.FlamerUid, GetFlamerSlotId(flamer, args.AmmoSlot)) != null)
                StartAmmoAction(ent, args, flamer.FlamerUid);

            return;
        }

        if (!TryGetUnloadableAmmoProvider(ent, args.Actor, args.SlotPath, out _, out var gun, out var ammo, out var hardpointAmmo, out _))
            return;

        var allowed = args.Action == VehicleAmmoLoaderSlotAction.Chamber
            ? _hardpointAmmo.CanChamberFromSlot((gun, hardpointAmmo), ammo, args.AmmoSlot)
            : _hardpointAmmo.GetUnloadAmount(hardpointAmmo, ammo, args.AmmoSlot) > 0;
        if (!allowed || _hardpointAmmo.GetAmmoBoxType((gun, hardpointAmmo), ammo, args.AmmoSlot) is not { } boxType)
            return;

        var delay = args.Action == VehicleAmmoLoaderSlotAction.Chamber ? hardpointAmmo.ChamberDelay : TimeSpan.Zero;
        StartAmmoAction(ent, args, gun, delay: delay, expectedAmmoType: boxType);
    }

    private void StartAmmoAction(
        Entity<VehicleAmmoLoaderComponent> ent,
        VehicleAmmoLoaderSelectMessage selection,
        EntityUid provider,
        EntityUid? used = null,
        TimeSpan delay = default,
        EntProtoId? expectedAmmoType = null)
    {
        var operation = new VehicleAmmoLoaderDoAfterEvent(
            selection.SlotPath, selection.AmmoSlot, selection.Action, GetNetEntity(provider), expectedAmmoType);
        var args = new DoAfterArgs(EntityManager, selection.Actor,
            delay > ent.Comp.LoadDelay ? delay : ent.Comp.LoadDelay, operation, ent, ent, used)
        {
            BreakOnMove = true,
            CancelDuplicate = false,
            DistanceThreshold = ent.Comp.InteractionRange,
            NeedHand = used != null,
        };
        _doAfter.TryStartDoAfter(args);
    }

    private void TrackOpenLoader(EntityUid loader, EntityUid user)
    {
        if (!_openLoadersByUser.TryGetValue(user, out var loaders))
        {
            loaders = new HashSet<EntityUid>();
            _openLoadersByUser[user] = loaders;
        }

        loaders.Add(loader);
    }

    private void UntrackOpenLoader(EntityUid loader, EntityUid user)
    {
        if (!_openLoadersByUser.TryGetValue(user, out var loaders))
            return;

        loaders.Remove(loader);
        if (loaders.Count == 0)
            _openLoadersByUser.Remove(user);
    }

    private void UpdateOpenLoaderUis(EntityUid user)
    {
        if (_net.IsClient || !_openLoadersByUser.TryGetValue(user, out var loaders))
            return;

        var toRemove = new List<EntityUid>();
        foreach (var loader in loaders)
        {
            if (!Exists(loader))
            {
                toRemove.Add(loader);
                continue;
            }

            UpdateUi(loader, user);
        }

        foreach (var loader in toRemove)
            loaders.Remove(loader);

        if (loaders.Count == 0)
            _openLoadersByUser.Remove(user);
    }

    private void UpdateOpenLoaderUisForVehicle(EntityUid vehicle)
    {
        if (_net.IsClient || _openLoadersByUser.Count == 0)
            return;

        var staleUsers = new List<EntityUid>();
        foreach (var (user, loaders) in _openLoadersByUser)
        {
            if (!Exists(user))
            {
                staleUsers.Add(user);
                continue;
            }

            var staleLoaders = new List<EntityUid>();
            foreach (var loader in loaders)
            {
                if (!Exists(loader))
                {
                    staleLoaders.Add(loader);
                    continue;
                }

                if (!_vehicle.TryGetVehicleFromInterior(loader, out var loaderVehicle) ||
                    loaderVehicle != vehicle)
                {
                    continue;
                }

                UpdateUi(loader, user);
            }

            foreach (var loader in staleLoaders)
                loaders.Remove(loader);

            if (loaders.Count == 0)
                staleUsers.Add(user);
        }

        foreach (var user in staleUsers)
            _openLoadersByUser.Remove(user);
    }

    private bool TryGetLoadableAmmoProvider(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        BulletBoxComponent box,
        VehicleSlotPath? slotPath,
        out EntityUid vehicle,
        out EntityUid ammoUid,
        out BallisticAmmoProviderComponent ammo,
        out VehicleHardpointAmmoComponent hardpointAmmo)
    {
        ammoUid = default;
        ammo = default!;
        hardpointAmmo = default!;
        vehicle = default;

        if (!_vehicle.TryGetVehicleFromInterior(loader.Owner, out var vehicleUid) || vehicleUid == null)
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-vehicle"), loader, user);
            return false;
        }

        vehicle = vehicleUid.Value;

        if (loader.Comp.BulletType != null && loader.Comp.BulletType != box.BulletType)
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-wrong-ammo"), loader, user);
            return false;
        }

        if (!TryComp(vehicle, out HardpointSlotsComponent? hardpoints) ||
            !TryComp(vehicle, out ItemSlotsComponent? itemSlots))
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), loader, user);
            return false;
        }

        if (!TryFindAmmoProvider(vehicle, hardpoints, itemSlots, loader.Comp, box, slotPath, out var provider, out var result))
        {
            var popup = result == AmmoLoaderLookupResult.WrongAmmo
                ? Loc.GetString("rmc-vehicle-ammo-loader-wrong-ammo")
                : Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint");
            _popup.PopupEntity(popup, loader, user);
            return false;
        }

        ammoUid = provider.AmmoUid;
        ammo = provider.Ammo;
        hardpointAmmo = provider.HardpointAmmo;
        return true;
    }

    private bool TryGetUnloadableAmmoProvider(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        VehicleSlotPath? slotPath,
        out EntityUid vehicle,
        out EntityUid ammoUid,
        out BallisticAmmoProviderComponent ammo,
        out VehicleHardpointAmmoComponent hardpointAmmo,
        out RefillableByBulletBoxComponent refill)
    {
        ammoUid = default;
        ammo = default!;
        hardpointAmmo = default!;
        refill = default!;
        vehicle = default;

        if (!_vehicle.TryGetVehicleFromInterior(loader.Owner, out var vehicleUid) || vehicleUid == null)
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-vehicle"), loader, user);
            return false;
        }

        vehicle = vehicleUid.Value;

        if (!TryComp(vehicle, out HardpointSlotsComponent? hardpoints) ||
            !TryComp(vehicle, out ItemSlotsComponent? itemSlots))
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), loader, user);
            return false;
        }

        if (!TryFindAmmoProvider(vehicle, hardpoints, itemSlots, loader.Comp, slotPath, out var provider))
        {
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), loader, user);
            return false;
        }

        ammoUid = provider.AmmoUid;
        ammo = provider.Ammo;
        hardpointAmmo = provider.HardpointAmmo;
        refill = provider.Refill;
        return true;
    }

    private bool TryFindAmmoProvider(
        EntityUid vehicle,
        HardpointSlotsComponent hardpoints,
        ItemSlotsComponent itemSlots,
        VehicleAmmoLoaderComponent loader,
        BulletBoxComponent box,
        VehicleSlotPath? slotPath,
        out VehicleMountedAmmoProvider provider,
        out AmmoLoaderLookupResult result)
    {
        provider = default;
        result = AmmoLoaderLookupResult.NotFound;

        if (slotPath is { IsValid: true } selectedPath)
        {
            if (!TryFindAmmoProvider(vehicle, hardpoints, itemSlots, loader, selectedPath, out provider))
                return false;

            if (_hardpointAmmo.AcceptsAmmoBox((provider.AmmoUid, provider.HardpointAmmo), box.BulletType))
                return true;

            result = AmmoLoaderLookupResult.WrongAmmo;
            return false;
        }

        foreach (var candidate in _topology.GetMountedAmmoProviders(vehicle, hardpoints, itemSlots))
        {
            if (!CanUseAmmoProvider(loader, candidate))
                continue;

            if (_hardpointAmmo.AcceptsAmmoBox((candidate.AmmoUid, candidate.HardpointAmmo), box.BulletType))
            {
                provider = candidate;
                return true;
            }

            result = AmmoLoaderLookupResult.WrongAmmo;
        }

        return false;
    }

    private bool TryFindAmmoProvider(
        EntityUid vehicle,
        HardpointSlotsComponent hardpoints,
        ItemSlotsComponent itemSlots,
        VehicleAmmoLoaderComponent loader,
        VehicleSlotPath? slotPath,
        out VehicleMountedAmmoProvider provider)
    {
        provider = default;

        if (slotPath is { IsValid: true } selectedPath)
        {
            if (!_topology.TryGetMountedAmmoProvider(vehicle, selectedPath, out provider, hardpoints, itemSlots))
                return false;

            return CanUseAmmoProvider(loader, provider);
        }

        foreach (var candidate in _topology.GetMountedAmmoProviders(vehicle, hardpoints, itemSlots))
        {
            if (!CanUseAmmoProvider(loader, candidate))
                continue;

            provider = candidate;
            return true;
        }

        return false;
    }

    private static bool CanUseAmmoProvider(VehicleAmmoLoaderComponent loader, VehicleMountedAmmoProvider provider)
    {
        return loader.HardpointType == null ||
               provider.Slot.HardpointType == loader.HardpointType;
    }

    private void UpdateUi(EntityUid loader, EntityUid user)
    {
        if (_net.IsClient || !_ui.IsUiOpen(loader, VehicleAmmoLoaderUiKey.Key, user))
            return;

        if (!TryComp(loader, out VehicleAmmoLoaderComponent? loaderComp))
            return;

        if (!_vehicle.TryGetVehicleFromInterior(loader, out var vehicleUid) || vehicleUid == null)
            return;

        if (!TryComp(vehicleUid.Value, out HardpointSlotsComponent? hardpoints) ||
            !TryComp(vehicleUid.Value, out ItemSlotsComponent? itemSlots))
        {
            return;
        }

        BulletBoxComponent? heldBox = null;
        var holdingFlamerTank = false;

        if (_hands.TryGetActiveItem(user, out var ammoUid))
        {
            holdingFlamerTank = !TryComp(ammoUid, out heldBox) &&
                                TryComp(ammoUid, out VehicleFlamerTankComponent? heldTankComp) &&
                                _solution.TryGetSolution(ammoUid.Value, heldTankComp.SolutionId, out _, out _);
        }

        var providers = _topology.GetMountedAmmoProviders(vehicleUid.Value, hardpoints, itemSlots);
        var flamerProviders = _topology.GetMountedFlamerProviders(vehicleUid.Value, hardpoints, itemSlots);
        var entries = new List<VehicleAmmoLoaderUiEntry>(providers.Count + flamerProviders.Count);

        foreach (var provider in providers)
        {
            if (!CanUseAmmoProvider(loaderComp, provider))
                continue;

            if (loaderComp.BulletType != null && loaderComp.BulletType != provider.Refill.BulletType)
                continue;

            entries.Add(new VehicleAmmoLoaderUiEntry
            {
                SlotPath = provider.Slot.Path,
                InstalledName = Name(provider.AmmoUid),
                InstalledEntity = GetNetEntity(provider.AmmoUid),
                AmmoPrototype = provider.Refill.BulletType,
                AmmoSlots = GetAmmoSlotUiEntries(heldBox, provider),
            });
        }

        foreach (var provider in flamerProviders)
        {
            if (!CanUseFlamerProvider(loaderComp, provider))
                continue;

            var totalSlots = 1 + provider.ExtraSlots;
            var flamerAmmoSlots = new List<VehicleAmmoLoaderUiAmmoSlot>(totalSlots);

            for (var i = 0; i < totalSlots; i++)
            {
                var insertedTank = _itemSlots.GetItemOrNull(provider.FlamerUid, GetFlamerSlotId(provider, i));
                var current = 0;
                var max = 0;

                if (insertedTank is { } tankUid &&
                    TryComp(tankUid, out VehicleFlamerTankComponent? tankComp) &&
                    _solution.TryGetSolution(tankUid, tankComp.SolutionId, out _, out var tankSol))
                {
                    current = (int)(float)tankSol.Volume;
                    max = (int)(float)tankSol.MaxVolume;
                }

                flamerAmmoSlots.Add(new VehicleAmmoLoaderUiAmmoSlot
                {
                    SlotIndex = i,
                    Rounds = current,
                    Capacity = max,
                    CanLoad = holdingFlamerTank && insertedTank == null,
                    CanUnload = insertedTank != null,
                });
            }

            entries.Add(new VehicleAmmoLoaderUiEntry
            {
                SlotPath = provider.Slot.Path,
                InstalledName = Name(provider.FlamerUid),
                InstalledEntity = GetNetEntity(provider.FlamerUid),
                AmmoSlots = flamerAmmoSlots,
            });
        }

        var state = new VehicleAmmoLoaderUiState
        {
            Hardpoints = entries,
            AmmoPrototype = heldBox?.BulletType,
        };
        _ui.ServerSendUiMessage(loader, VehicleAmmoLoaderUiKey.Key, new VehicleAmmoLoaderStateMessage(state), user);
    }

    private List<VehicleAmmoLoaderUiAmmoSlot> GetAmmoSlotUiEntries(
        BulletBoxComponent? heldBox,
        VehicleMountedAmmoProvider provider)
    {
        var gun = (provider.AmmoUid, provider.HardpointAmmo);
        var entries = new List<VehicleAmmoLoaderUiAmmoSlot>();
        foreach (var slot in _hardpointAmmo.GetAmmoQueueSlots(provider.HardpointAmmo, provider.Ammo))
        {
            var boxType = _hardpointAmmo.GetAmmoBoxType(gun, provider.Ammo, slot.SlotIndex);
            var canLoad = heldBox != null &&
                          _hardpointAmmo.GetLoadAmount(gun, provider.Ammo, slot.SlotIndex, heldBox.BulletType, heldBox.Amount) > 0;
            var canUnload = boxType != null &&
                            _hardpointAmmo.GetUnloadAmount(provider.HardpointAmmo, provider.Ammo, slot.SlotIndex) > 0;
            entries.Add(new VehicleAmmoLoaderUiAmmoSlot
            {
                SlotIndex = slot.SlotIndex,
                Rounds = slot.Rounds,
                Capacity = slot.Capacity,
                CanLoad = canLoad,
                CanUnload = canUnload,
                AmmoPrototype = boxType,
                CanChamber = _hardpointAmmo.CanChamberFromSlot(gun, provider.Ammo, slot.SlotIndex),
            });
        }

        return entries;
    }

    private void DoLoadAmmoSlot(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        Entity<BulletBoxComponent> box,
        EntityUid ammoUid,
        BallisticAmmoProviderComponent ammo,
        VehicleHardpointAmmoComponent hardpointAmmo,
        int ammoSlot)
    {
        var gun = (ammoUid, hardpointAmmo);
        var boxType = box.Comp.BulletType;
        var transferAmount = _hardpointAmmo.GetLoadAmount(gun, ammo, ammoSlot, boxType, box.Comp.Amount);
        if (transferAmount <= 0)
            return;

        if (!_bulletBox.TryConsume(box, transferAmount))
            return;

        if (!_hardpointAmmo.TryLoadIntoSlot(gun, ammo, ammoSlot, boxType, transferAmount))
        {
            _bulletBox.TryAdd(box, transferAmount);
            return;
        }

        if (box.Comp.Amount <= 0)
            _hands.TryDrop(user, box.Owner, Transform(loader.Owner).Coordinates, checkActionBlocker: false, doDropInteraction: false);

        _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-loaded", ("amount", transferAmount), ("target", ammoUid)), loader, user);
    }

    private void DoDirectUnloadAmmoSlot(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        EntityUid ammoUid,
        BallisticAmmoProviderComponent ammo,
        VehicleHardpointAmmoComponent hardpointAmmo,
        int ammoSlot,
        EntProtoId boxType)
    {
        var gun = (ammoUid, hardpointAmmo);
        var amount = _hardpointAmmo.TryUnloadFromSlot(gun, ammo, ammoSlot, int.MaxValue);
        if (amount > 0)
        {
            SpawnUnloadedAmmo(user, boxType, amount);
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-unloaded", ("amount", amount), ("target", ammoUid)), loader, user);
        }
    }

    private bool IsHandheldFlamerTank(EntityUid uid)
    {
        return HasComp<VehicleFlamerTankComponent>(uid);
    }

    private static string GetFlamerSlotId(VehicleMountedFlamerProvider provider, int ammoSlot)
    {
        return VehicleFlamerTankSlotsComponent.GetSlotId(provider.FlamerAmmo.SlotId, ammoSlot);
    }

    private static bool CanUseFlamerProvider(VehicleAmmoLoaderComponent loader, VehicleMountedFlamerProvider provider)
    {
        return loader.HardpointType == null ||
               provider.Slot.HardpointType == loader.HardpointType;
    }

    private bool TryGetLoadableFlamerProvider(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        VehicleSlotPath? slotPath,
        out VehicleMountedFlamerProvider provider,
        bool quiet = false)
    {
        provider = default;

        if (!_vehicle.TryGetVehicleFromInterior(loader.Owner, out var vehicleUid) || vehicleUid == null)
        {
            if (!quiet)
                _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-vehicle"), loader, user);
            return false;
        }

        if (!TryComp(vehicleUid.Value, out HardpointSlotsComponent? hardpoints) ||
            !TryComp(vehicleUid.Value, out ItemSlotsComponent? itemSlots))
        {
            if (!quiet)
                _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), loader, user);
            return false;
        }

        if (slotPath is { IsValid: true } selectedPath)
        {
            if (!_topology.TryGetMountedFlamerProvider(vehicleUid.Value, selectedPath, out provider, hardpoints, itemSlots))
            {
                if (!quiet)
                    _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), loader, user);
                return false;
            }

            return CanUseFlamerProvider(loader.Comp, provider);
        }

        foreach (var candidate in _topology.GetMountedFlamerProviders(vehicleUid.Value, hardpoints, itemSlots))
        {
            if (!CanUseFlamerProvider(loader.Comp, candidate))
                continue;

            provider = candidate;
            return true;
        }

        if (!quiet)
            _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-no-hardpoint"), loader, user);
        return false;
    }

    private bool CanLoadFlamer(EntityUid tankUid, VehicleMountedFlamerProvider provider, int ammoSlot)
    {
        return ammoSlot >= 0 && ammoSlot <= provider.ExtraSlots &&
               _solution.TryGetSolution(tankUid, provider.FlamerAmmo.SolutionId, out _, out _) &&
               _itemSlots.GetItemOrNull(provider.FlamerUid, GetFlamerSlotId(provider, ammoSlot)) == null;
    }

    private void DoLoadFlamerSlot(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        EntityUid tankUid,
        VehicleMountedFlamerProvider provider,
        int ammoSlot)
    {
        if (!CanLoadFlamer(tankUid, provider, ammoSlot))
            return;

        var slotId = GetFlamerSlotId(provider, ammoSlot);
        if (!_itemSlots.TryInsert(provider.FlamerUid, slotId, tankUid, null))
            return;

        _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-loaded", ("amount", 1), ("target", provider.FlamerUid)), loader, user);
    }

    private void DoUnloadFlamerSlot(
        Entity<VehicleAmmoLoaderComponent> loader,
        EntityUid user,
        VehicleMountedFlamerProvider provider,
        int ammoSlot)
    {
        var slotId = GetFlamerSlotId(provider, ammoSlot);
        if (ammoSlot < 0 || ammoSlot > provider.ExtraSlots)
            return;

        if (!_itemSlots.TryEject(provider.FlamerUid, slotId, null, out var ejectedItem))
            return;

        _hands.PickupOrDrop(user, ejectedItem.Value);
        _popup.PopupEntity(Loc.GetString("rmc-vehicle-ammo-loader-unloaded", ("amount", 1), ("target", provider.FlamerUid)), loader, user);
    }

    private void SpawnUnloadedAmmo(EntityUid user, EntProtoId prototype, int amount)
    {
        var remaining = amount;
        while (remaining > 0)
        {
            var spawned = Spawn(prototype, Transform(user).Coordinates);
            if (!TryComp(spawned, out BulletBoxComponent? box))
            {
                _hands.PickupOrDrop(user, spawned);
                remaining--;
                continue;
            }

            var boxMax = Math.Max(1, box.Max);
            var boxAmount = Math.Min(remaining, boxMax);
            if (!_bulletBox.TrySetAmount((spawned, box), boxAmount))
            {
                Del(spawned);
                return;
            }

            _hands.PickupOrDrop(user, spawned);
            remaining -= boxAmount;
        }
    }

}

internal enum AmmoLoaderLookupResult : byte
{
    NotFound,
    WrongAmmo,
}

[Serializable, NetSerializable]
public sealed partial class VehicleAmmoLoaderDoAfterEvent : DoAfterEvent
{
    [DataField(required: true)]
    public VehicleSlotPath SlotPath;

    [DataField]
    public int AmmoSlot;

    [DataField]
    public VehicleAmmoLoaderSlotAction Action;

    [DataField]
    public NetEntity Provider;

    /// <summary>
    /// Ammunition type selected for a ballistic unload or chamber action.
    /// </summary>
    [DataField]
    public EntProtoId? ExpectedAmmoType;

    public VehicleAmmoLoaderDoAfterEvent()
    {
    }

    public VehicleAmmoLoaderDoAfterEvent(
        VehicleSlotPath slotPath,
        int ammoSlot,
        VehicleAmmoLoaderSlotAction action,
        NetEntity provider,
        EntProtoId? expectedAmmoType)
    {
        SlotPath = slotPath;
        AmmoSlot = ammoSlot;
        Action = action;
        Provider = provider;
        ExpectedAmmoType = expectedAmmoType;
    }

    public override DoAfterEvent Clone()
    {
        return new VehicleAmmoLoaderDoAfterEvent(SlotPath, AmmoSlot, Action, Provider, ExpectedAmmoType);
    }

    public override bool IsDuplicate(DoAfterEvent other)
    {
        return other is VehicleAmmoLoaderDoAfterEvent loaderEvent
               && loaderEvent.SlotPath == SlotPath
               && loaderEvent.AmmoSlot == AmmoSlot
               && loaderEvent.Action == Action
               && loaderEvent.Provider == Provider
               && loaderEvent.ExpectedAmmoType == ExpectedAmmoType;
    }
}
