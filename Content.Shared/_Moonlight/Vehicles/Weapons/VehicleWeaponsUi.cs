using System;
using System.Collections.Generic;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vehicles;

[Serializable, NetSerializable]
public enum VehicleWeaponsUiKey : byte
{
    Key,
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleWeaponsUiEntry
{
    [DataField]
    public string SlotId = string.Empty;

    [DataField]
    public NetEntity? MountedEntity;

    [DataField]
    public string? InstalledName;

    public bool HasItem => MountedEntity != null;

    [DataField]
    public bool Selectable;

    [DataField]
    public bool Selected;

    [DataField]
    public int AmmoCount;

    [DataField]
    public int AmmoCapacity;

    [DataField]
    public bool HasAmmo;

    [DataField]
    public int ReserveCount;

    [DataField]
    public int ReserveCapacity;

    [DataField]
    public float Integrity;

    [DataField]
    public float MaxIntegrity;

    [DataField]
    public bool HasIntegrity;

    [DataField]
    public float CooldownRemaining;

    [DataField]
    public float CooldownTotal;
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleWeaponsUiState
{
    [DataField]
    public List<VehicleWeaponsUiEntry> Hardpoints = new();

    [DataField]
    public bool CanToggleStabilization;

    [DataField]
    public bool StabilizationEnabled;

    [DataField]
    public bool CanToggleAuto;

    [DataField]
    public bool AutoEnabled;
}

[Serializable, NetSerializable]
public sealed class VehicleWeaponsSelectMessage : BoundUserInterfaceMessage
{
    public readonly NetEntity? MountedEntity;

    public VehicleWeaponsSelectMessage(NetEntity? mountedEntity)
    {
        MountedEntity = mountedEntity;
    }
}

[Serializable, NetSerializable]
public sealed class VehicleWeaponsStabilizationMessage : BoundUserInterfaceMessage
{
    public readonly bool Enabled;

    public VehicleWeaponsStabilizationMessage(bool enabled)
    {
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class VehicleWeaponsAutoModeMessage : BoundUserInterfaceMessage
{
    public readonly bool Enabled;

    public VehicleWeaponsAutoModeMessage(bool enabled)
    {
        Enabled = enabled;
    }
}

[Serializable, NetSerializable]
public sealed class VehicleWeaponsCooldownFeedbackMessage : BoundUserInterfaceMessage
{
    public readonly float RemainingSeconds;

    public VehicleWeaponsCooldownFeedbackMessage(float remainingSeconds)
    {
        RemainingSeconds = remainingSeconds;
    }
}
