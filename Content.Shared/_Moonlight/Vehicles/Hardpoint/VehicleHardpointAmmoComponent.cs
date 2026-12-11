using Content.Shared._Moonlight.Vehicles;
using System;
using System.Collections.Generic;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Moonlight.Vehicles;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class VehicleHardpointAmmoComponent : Component
{
    [DataField, AutoNetworkedField]
    public int MagazineSize = 1;

    [DataField, AutoNetworkedField]
    public int MaxStoredMagazines = 0;

    [DataField, AutoNetworkedField]
    public int StoredMagazines = 0;

    [DataField, AutoNetworkedField]
    public int StoredRounds = 0;

    [DataField, AutoNetworkedField]
    public List<int> StoredRoundSlots = new();

    /// <summary>
    /// Ammunition box and cartridge pairs for guns with a manually loaded chamber.
    /// </summary>
    [DataField]
    public Dictionary<EntProtoId, EntProtoId> AmmoTypes = new();

    [DataField]
    public TimeSpan ChamberDelay;

    [DataField]
    public Dictionary<int, EntProtoId> ReserveAmmoTypes = new();
}
