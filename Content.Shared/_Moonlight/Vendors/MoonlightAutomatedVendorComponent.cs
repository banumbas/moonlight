using Content.Shared.Whitelist;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization.Manager.Attributes;

namespace Content.Shared._Moonlight.Vendors;

/// <summary>
/// Attached to automated vendor machines to define their sections and entries (items available for purchase).
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true, fieldDeltas: true)]
[Access(typeof(SharedMoonlightAutomatedVendorSystem))]
public sealed partial class MoonlightAutomatedVendorComponent : Component
{
    /// <summary>
    /// List of sections (categories) available in this vendor.
    /// Each section contains entries (items).
    /// </summary>
    [DataField, AutoNetworkedField, AlwaysPushInheritance]
    public List<MoonlightVendorSection> Sections = new();

    /// <summary>
    /// Accepts previously issued items back into this machine's stock.
    /// </summary>
    [DataField, AutoNetworkedField]
    public bool AcceptReturns;

    /// <summary>
    /// The specific type of points this vendor uses.
    /// If null, it uses the standard Points pool from the user.
    /// If set (e.g. "Medical"), it pulls from the user's ExtraPoints under that key.
    /// </summary>
    [DataField, AutoNetworkedField]
    public string? PointsType;

    /// <summary>
    /// If set, the user must pass this whitelist to open the vendor UI.
    /// This allows restricting vendors to specific roles or tags.
    /// </summary>
    [DataField, AutoNetworkedField]
    public EntityWhitelist? UserWhitelist;

    /// <summary>
    /// The sound played when an item is purchased and vended.
    /// </summary>
    [DataField, ViewVariables(VVAccess.ReadWrite)]
    public SoundSpecifier? Sound;
}
