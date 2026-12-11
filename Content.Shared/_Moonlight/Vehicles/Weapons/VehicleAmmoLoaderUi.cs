using System;
using System.Collections.Generic;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vehicles;

[Serializable, NetSerializable]
public enum VehicleAmmoLoaderUiKey : byte
{
    Key,
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleAmmoLoaderUiEntry
{
    [DataField]
    public VehicleSlotPath SlotPath;

    [DataField]
    public string InstalledName = string.Empty;

    [DataField]
    public NetEntity? InstalledEntity;

    [DataField]
    public EntProtoId? AmmoPrototype;

    [DataField]
    public List<VehicleAmmoLoaderUiAmmoSlot> AmmoSlots = new();

    public bool CanLoad => AmmoSlots.Exists(static slot => slot.CanLoad);
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleAmmoLoaderUiAmmoSlot
{
    [DataField]
    public int SlotIndex;

    [DataField]
    public int Rounds;

    [DataField]
    public int Capacity;

    [DataField]
    public bool CanLoad;

    [DataField]
    public bool CanUnload;

    public bool IsReadySlot => SlotIndex == 0;

    [DataField]
    public EntProtoId? AmmoPrototype;

    [DataField]
    public bool CanChamber;
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleAmmoLoaderUiState
{
    [DataField]
    public List<VehicleAmmoLoaderUiEntry> Hardpoints = new();

    [DataField]
    public EntProtoId? AmmoPrototype;
}

[Serializable, NetSerializable]
public enum VehicleAmmoLoaderSlotAction : byte
{
    Load,
    Unload,
    Chamber,
}

[Serializable, NetSerializable]
public sealed class VehicleAmmoLoaderRequestStateMessage : BoundUserInterfaceMessage;

[Serializable, NetSerializable]
public sealed class VehicleAmmoLoaderStateMessage(VehicleAmmoLoaderUiState state) : BoundUserInterfaceMessage
{
    public readonly VehicleAmmoLoaderUiState State = state;
}

[Serializable, NetSerializable]
public sealed class VehicleAmmoLoaderSelectMessage : BoundUserInterfaceMessage
{
    public readonly VehicleSlotPath SlotPath;
    public readonly int AmmoSlot;
    public readonly VehicleAmmoLoaderSlotAction Action;

    public VehicleAmmoLoaderSelectMessage(
        VehicleSlotPath slotPath,
        int ammoSlot,
        VehicleAmmoLoaderSlotAction action)
    {
        SlotPath = slotPath;
        AmmoSlot = ammoSlot;
        Action = action;
    }
}
