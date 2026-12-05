using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.PMC;

[Serializable, NetSerializable]
public enum PMCTransportUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class PMCTransportSelectMessage(ProtoId<PMCTransportPrototype> transport) : BoundUserInterfaceMessage
{
    public readonly ProtoId<PMCTransportPrototype> Transport = transport;
}

[Serializable, NetSerializable]
public sealed class PMCTransportUiState(
    ProtoId<PMCTransportPrototype>[] available,
    ProtoId<PMCTransportPrototype>? selected) : BoundUserInterfaceState
{
    public readonly ProtoId<PMCTransportPrototype>[] Available = available;
    public readonly ProtoId<PMCTransportPrototype>? Selected = selected;
}
