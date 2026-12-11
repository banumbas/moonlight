using System;
using System.Collections.Generic;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vehicles.Supply;

[Serializable, NetSerializable]
public enum VehicleSupplyUIKey
{
    Key
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleSupplyEntryState
{
    [DataField]
    public string Id;

    [DataField]
    public string Name;

    [DataField]
    public int Count;

    public VehicleSupplyEntryState()
    {
        Id = string.Empty;
        Name = string.Empty;
    }

    public VehicleSupplyEntryState(string id, string name, int count)
    {
        Id = id;
        Name = name;
        Count = count;
    }
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleSupplyUiState
{
    [DataField]
    public VehicleSupplyLiftMode? LiftMode;

    [DataField]
    public bool Busy;

    [DataField]
    public string? ActiveVehicleId;

    [DataField]
    public string? SelectedVehicleId;

    [DataField]
    public int SelectedCopyIndex;

    [DataField]
    public VehicleSupplyPreviewState? Preview;

    [DataField]
    public List<VehicleSupplyEntryState> Available = new();
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleSupplyPreviewState
{
    [DataField]
    public List<VehicleHardpointLayerState> Layers = new();

    [DataField]
    public List<VehicleSupplyPreviewOverlay> Overlays = new();
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class VehicleSupplyPreviewOverlay
{
    [DataField]
    public string Rsi = string.Empty;

    [DataField]
    public string State = string.Empty;

    [DataField]
    public int Order;

    [DataField]
    public VehicleTurretPreviewOffset Offset;
}

[Serializable, NetSerializable]
public sealed class VehicleSupplySelectMsg : BoundUserInterfaceMessage
{
    public string VehicleId;
    public int CopyIndex;

    public VehicleSupplySelectMsg(string vehicleId, int copyIndex)
    {
        VehicleId = vehicleId;
        CopyIndex = copyIndex;
    }
}

[Serializable, NetSerializable]
public sealed class VehicleSupplyLiftMsg : BoundUserInterfaceMessage
{
    public bool Raise;

    public VehicleSupplyLiftMsg(bool raise)
    {
        Raise = raise;
    }
}
