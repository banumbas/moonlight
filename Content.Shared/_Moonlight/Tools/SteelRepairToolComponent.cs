using Robust.Shared.GameStates;

namespace Content.Shared._Moonlight.Tools;

[RegisterComponent, NetworkedComponent]
public sealed partial class SteelRepairToolComponent : Component
{
    [DataField]
    public int SteelCost = 1;

    [DataField]
    public int RebuildSteelCost = 2;

    [DataField]
    public float HardpointRepairFraction = 0.25f;

    [DataField]
    public float ObjectRepairAmount = 50f;
}
