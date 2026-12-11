using Robust.Shared.Prototypes;

namespace Content.Server._Moonlight.Vendors;

[RegisterComponent, Access(typeof(MoonlightAutomatedVendorSystem))]
public sealed partial class MoonlightVendorIssuedItemComponent : Component
{
    [DataField]
    public EntityUid Vendor;

    [DataField]
    public string Section = string.Empty;

    [DataField]
    public EntProtoId Entry;
}
