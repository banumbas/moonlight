using Content.Shared._Moonlight.Vehicles;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Moonlight.Vehicles;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleFlamerTankSlotsComponent : Component
{
    [DataField, AutoNetworkedField]
    public int MaxTanks = 1;

    [DataField]
    public EntProtoId? StartingItem;

    public static string GetSlotId(string feedSlot, int index)
        => index == 0 ? feedSlot : $"{feedSlot}_{index + 1}";
}
