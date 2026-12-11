using System;
using System.Collections.Generic;
using Robust.Shared.GameObjects;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vehicles;

[Serializable, NetSerializable]
public enum HardpointUiKey : byte
{
    Key,
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class HardpointUiEntry
{
    [DataField]
    public string SlotId = string.Empty;

    [DataField]
    public string? InstalledName;

    [DataField]
    public NetEntity? InstalledEntity;

    [DataField]
    public float Integrity;

    [DataField]
    public float MaxIntegrity;

    [DataField]
    public bool HasIntegrity;

    [DataField]
    public bool Removing;

    public bool HasItem => InstalledEntity != null;
}

[Serializable, NetSerializable, DataDefinition]
public sealed partial class HardpointUiState
{
    [DataField]
    public List<HardpointUiEntry> Hardpoints = new();

    [DataField]
    public float FrameIntegrity;

    [DataField]
    public float FrameMaxIntegrity;

    [DataField]
    public bool HasFrameIntegrity;

    [DataField]
    public string? Error;
}

[Serializable, NetSerializable]
public sealed class HardpointRemoveMessage : BoundUserInterfaceMessage
{
    public readonly string SlotId;

    public HardpointRemoveMessage(string slotId)
    {
        SlotId = slotId;
    }
}
