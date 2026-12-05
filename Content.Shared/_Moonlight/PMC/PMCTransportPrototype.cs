using Robust.Shared.Prototypes;

namespace Content.Shared._Moonlight.PMC;

[Prototype("pmcTransport")]
public sealed partial class PMCTransportPrototype : IPrototype
{
    [IdDataField]
    public string ID { get; private set; } = default!;

    [DataField(required: true)]
    public LocId Name;

    [DataField(required: true)]
    public TimeSpan UnlockAfter;
}
