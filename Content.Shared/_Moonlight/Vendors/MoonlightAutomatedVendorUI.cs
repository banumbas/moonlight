using Robust.Shared.Serialization;

namespace Content.Shared._Moonlight.Vendors;

/// <summary>
/// UI Key for the automated vendor interface.
/// </summary>
[Serializable, NetSerializable]
public enum MoonlightAutomatedVendorUI : byte
{
    Key
}

/// <summary>
/// Sent by the client to the server when the user clicks the "Vend" button on an entry.
/// </summary>
[Serializable, NetSerializable]
public sealed class MoonlightVendorVendBuiMsg : BoundUserInterfaceMessage
{
    /// <summary>
    /// The index of the section in the vendor's section list.
    /// </summary>
    public readonly int Section;

    /// <summary>
    /// The index of the entry within the chosen section.
    /// </summary>
    public readonly int Entry;

    public MoonlightVendorVendBuiMsg(int section, int entry)
    {
        Section = section;
        Entry = entry;
    }
}
