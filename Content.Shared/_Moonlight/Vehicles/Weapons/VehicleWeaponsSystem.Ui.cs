using System;
using System.Collections.Generic;
using Content.Shared.Buckle.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.UserInterface;
using Content.Shared._Moonlight.Vehicles;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;

namespace Content.Shared._Moonlight.Vehicles;

public sealed partial class VehicleWeaponsSystem
{
    internal void RefreshVehicleWeaponsUi(EntityUid vehicle)
    {
        if (_net.IsClient)
            return;

        if (!TryComp(vehicle, out VehicleWeaponsComponent? weapons))
            return;

        UpdateWeaponsUiForAllOperators(vehicle, weapons);
    }

    private void OnWeaponsUiOpened(Entity<VehicleWeaponsSeatComponent> ent, ref BoundUIOpenedEvent args)
    {
        if (!Equals(args.UiKey, VehicleWeaponsUiKey.Key))
            return;

        if (!_vehicle.TryGetVehicleFromInterior(ent.Owner, out var vehicle) || vehicle == null)
            return;

        var vehicleUid = vehicle.Value;
        if (!TryComp(vehicleUid, out VehicleWeaponsComponent? weapons))
            return;

        var viewer = args.Actor;
        if (viewer == default || !Exists(viewer))
            return;

        UpdateWeaponsUi(ent.Owner, vehicleUid, weapons, operatorUid: viewer);
    }

    private void OnWeaponsUiClosed(Entity<VehicleWeaponsSeatComponent> ent, ref BoundUIClosedEvent args)
    {
        if (!Equals(args.UiKey, VehicleWeaponsUiKey.Key))
            return;
    }

    private void OnWeaponsSelect(Entity<VehicleWeaponsSeatComponent> ent, ref VehicleWeaponsSelectMessage args)
    {
        if (!Equals(args.UiKey, VehicleWeaponsUiKey.Key))
            return;

        if (args.Actor == default || !Exists(args.Actor))
            return;

        if (!CanUseHardpointActions(args.Actor, forUi: true))
            return;

        var mountedWeapon = args.MountedEntity != null
            ? GetEntity(args.MountedEntity.Value)
            : (EntityUid?) null;

        TrySelectHardpoint(ent.Owner, args.Actor, mountedWeapon, fromUi: true);
    }

    private void OnWeaponsStabilization(Entity<VehicleWeaponsSeatComponent> ent, ref VehicleWeaponsStabilizationMessage args)
    {
        if (!Equals(args.UiKey, VehicleWeaponsUiKey.Key))
            return;

        if (args.Actor == default || !Exists(args.Actor))
            return;

        if (!_vehicle.TryGetVehicleFromInterior(ent.Owner, out var vehicle) || vehicle == null)
            return;

        var vehicleUid = vehicle.Value;
        if (!TryComp(vehicleUid, out VehicleWeaponsComponent? weapons) || weapons.Operator != args.Actor)
            return;

        if (!TryComp(args.Actor, out BuckleComponent? buckle) || buckle.BuckledTo != ent.Owner)
            return;

        HardpointSlotsComponent? hardpoints = null;
        ItemSlotsComponent? itemSlots = null;
        if (!Resolve(vehicleUid, ref hardpoints, logMissing: false) ||
            !Resolve(vehicleUid, ref itemSlots, logMissing: false))
        {
            return;
        }

        if (!weapons.OperatorSelections.TryGetValue(args.Actor, out var selectedWeapon) ||
            !Exists(selectedWeapon))
        {
            return;
        }

        if (!TryComp(selectedWeapon, out VehicleTurretComponent? turret) ||
            !_turret.TryResolveRotationTarget(selectedWeapon, out var targetUid, out var targetTurret))
        {
            return;
        }

        if (!targetTurret.RotateToCursor)
            return;

        targetTurret.StabilizedRotation = args.Enabled;
        var vehicleRot = _transform.GetWorldRotation(vehicleUid);
        var currentWorld = (targetTurret.WorldRotation + vehicleRot).Reduced();
        if (args.Enabled)
            targetTurret.TargetRotation = currentWorld;
        else
            targetTurret.TargetRotation = targetTurret.WorldRotation;
        Dirty(targetUid, targetTurret);

        UpdateWeaponsUiForAllOperators(vehicleUid, weapons, hardpoints, itemSlots);
    }

    private void OnWeaponsAutoMode(Entity<VehicleWeaponsSeatComponent> ent, ref VehicleWeaponsAutoModeMessage args)
    {
        if (!Equals(args.UiKey, VehicleWeaponsUiKey.Key))
            return;

        if (args.Actor == default || !Exists(args.Actor))
            return;

        if (!_vehicle.TryGetVehicleFromInterior(ent.Owner, out var vehicle) || vehicle == null)
            return;

        var vehicleUid = vehicle.Value;
        if (!TryComp(vehicleUid, out VehicleWeaponsComponent? weapons) || weapons.Operator != args.Actor)
            return;

        if (!TryComp(args.Actor, out BuckleComponent? buckle) || buckle.BuckledTo != ent.Owner)
            return;

        if (!TryComp(vehicleUid, out VehicleDeployableComponent? deployable))
            return;

        deployable.AutoTurretEnabled = args.Enabled;
        Dirty(vehicleUid, deployable);

        UpdateWeaponsUiForAllOperators(vehicleUid, weapons);
    }

    private void UpdateWeaponsUi(
        EntityUid seat,
        EntityUid vehicle,
        VehicleWeaponsComponent? weapons = null,
        HardpointSlotsComponent? hardpoints = null,
        ItemSlotsComponent? itemSlots = null,
        EntityUid? operatorUid = null)
    {
        if (_net.IsClient)
            return;

        if (!TryComp(seat, out VehicleWeaponsSeatComponent? seatComp))
            return;

        if (!Resolve(vehicle, ref weapons, logMissing: false))
            return;

        if (!Resolve(vehicle, ref hardpoints, logMissing: false))
            return;

        if (!Resolve(vehicle, ref itemSlots, logMissing: false))
            return;

        if (operatorUid == null)
            operatorUid = weapons.Operator;

        VehicleWeaponsSeatComponent? operatorSeatComp = null;
        if (operatorUid != null)
            TryGetUserWeaponsSeat(operatorUid.Value, out _, out operatorSeatComp);

        EntityUid? operatorSelection = null;
        if (operatorUid != null &&
            weapons.OperatorSelections.TryGetValue(operatorUid.Value, out var selectedWeapon))
        {
            operatorSelection = selectedWeapon;
        }

        if (operatorSelection == null &&
            operatorUid != null &&
            operatorSeatComp != null &&
            !operatorSeatComp.AllowUiSelection &&
            weapons.Operator is { } primaryOperator &&
            weapons.OperatorSelections.TryGetValue(primaryOperator, out var primarySelection))
        {
            operatorSelection = primarySelection;
        }

        var mountedSlots = _topology.GetMountedSlots(vehicle, hardpoints, itemSlots);
        var entries = new List<VehicleWeaponsUiEntry>(mountedSlots.Count);
        var canUseHardpointActions = operatorUid == null || CanUseHardpointActions(operatorUid.Value, forUi: true);

        foreach (var mountedSlot in mountedSlots)
        {
            entries.Add(CreateMountedSlotUiEntry(
                mountedSlot,
                weapons,
                operatorUid,
                operatorSelection,
                canUseHardpointActions,
                operatorSeatComp));
        }

        var canToggleStabilization = false;
        var stabilizationEnabled = false;
        var canToggleAuto = false;
        var autoEnabled = false;

        var canControlToggles = operatorUid != null && weapons.Operator == operatorUid;
        if (canControlToggles &&
            operatorSelection != null &&
            Exists(operatorSelection.Value) &&
            TryComp(operatorSelection.Value, out VehicleTurretComponent? selectedTurret) &&
            _turret.TryResolveRotationTarget(operatorSelection.Value, out _, out var targetTurret))
        {
            stabilizationEnabled = targetTurret.StabilizedRotation;
            canToggleStabilization = targetTurret.RotateToCursor;
        }

        if (canControlToggles &&
            TryComp(vehicle, out VehicleDeployableComponent? deployable))
        {
            canToggleAuto = true;
            autoEnabled = deployable.AutoTurretEnabled;
        }

        seatComp.Ui = new VehicleWeaponsUiState
        {
            Hardpoints = entries,
            CanToggleStabilization = canToggleStabilization,
            StabilizationEnabled = stabilizationEnabled,
            CanToggleAuto = canToggleAuto,
            AutoEnabled = autoEnabled,
        };
        Dirty(seat, seatComp);
    }

    private VehicleWeaponsUiEntry CreateMountedSlotUiEntry(
        VehicleMountedSlot mountedSlot,
        VehicleWeaponsComponent weapons,
        EntityUid? operatorUid,
        EntityUid? operatorSelection,
        bool canUseHardpointActions,
        VehicleWeaponsSeatComponent? operatorSeatComp)
    {
        var entry = new VehicleWeaponsUiEntry
        {
            SlotId = mountedSlot.CompositeId,
        };

        if (mountedSlot.Item is not { } item)
            return entry;

        var slotAllowed = operatorSeatComp == null || IsHardpointTypeAllowed(operatorSeatComp, mountedSlot.HardpointType);
        var occupiedByOther = weapons.HardpointOperators.TryGetValue(item, out var slotOperator) && slotOperator != operatorUid;
        var sharedSelection = IsSharedHardpointType(mountedSlot.HardpointType);

        entry.MountedEntity = GetNetEntity(item);
        entry.InstalledName = Name(item);
        entry.Selectable = canUseHardpointActions &&
                           slotAllowed &&
                           (!occupiedByOther || sharedSelection) &&
                           HasComp<VehicleTurretComponent>(item);
        entry.Selected = operatorSelection == item;

        if (TryComp(item, out GunComponent? gun))
        {
            var ammoEv = new GetAmmoCountEvent();
            RaiseLocalEvent(item, ref ammoEv);
            entry.AmmoCount = ammoEv.Count;
            entry.AmmoCapacity = ammoEv.Capacity;
            entry.HasAmmo = ammoEv.Capacity > 0;

            if (gun.FireRateModified > 0f)
                entry.CooldownTotal = 1f / gun.FireRateModified;

            var remaining = gun.NextFire - _timing.CurTime;
            if (remaining > TimeSpan.Zero)
                entry.CooldownRemaining = (float) remaining.TotalSeconds;
        }

        if (TryComp(item, out VehicleHardpointAmmoComponent? hardpointAmmo) &&
            TryComp(item, out BallisticAmmoProviderComponent? ammoProvider))
        {
            var magazineSize = _hardpointAmmo.GetMagazineSize(hardpointAmmo, ammoProvider);
            entry.AmmoCapacity = _hardpointAmmo.GetReadyCapacity(hardpointAmmo, ammoProvider);
            entry.ReserveCount = _hardpointAmmo.GetStoredRounds(hardpointAmmo, magazineSize);
            entry.ReserveCapacity = _hardpointAmmo.GetMaxStoredRounds(hardpointAmmo, magazineSize);
        }

        if (TryComp(item, out HardpointIntegrityComponent? hardpointIntegrity))
        {
            entry.Integrity = hardpointIntegrity.Integrity;
            entry.MaxIntegrity = hardpointIntegrity.MaxIntegrity;
            entry.HasIntegrity = true;
        }

        return entry;
    }

    private void UpdateWeaponsUiForAllOperators(
        EntityUid vehicle,
        VehicleWeaponsComponent weapons,
        HardpointSlotsComponent? hardpoints = null,
        ItemSlotsComponent? itemSlots = null,
        bool refreshActions = false)
    {
        var query = EntityQueryEnumerator<VehicleWeaponsOperatorComponent>();
        while (query.MoveNext(out var operatorUid, out var operatorComp))
        {
            if (operatorComp.Vehicle != vehicle)
                continue;

            if (!TryGetUserWeaponsSeat(operatorUid, out var seat, out _))
                continue;

            if (refreshActions)
                RefreshHardpointActions(operatorUid, vehicle, weapons, operatorComp, hardpoints, itemSlots);

            UpdateWeaponsUi(seat, vehicle, weapons, hardpoints, itemSlots, operatorUid);
        }
    }
}
