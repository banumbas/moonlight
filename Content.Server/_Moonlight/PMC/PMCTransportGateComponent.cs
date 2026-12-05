using Content.Shared._Moonlight.PMC;
using Robust.Shared.Prototypes;

namespace Content.Server._Moonlight.PMC;

[RegisterComponent, Access(typeof(PMCTransportSystem))]
public sealed partial class PMCTransportGateComponent : Component
{
    [DataField(required: true)]
    public ProtoId<PMCTransportPrototype> Transport;
}
