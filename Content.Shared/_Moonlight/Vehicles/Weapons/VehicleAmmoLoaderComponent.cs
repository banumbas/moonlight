using Content.Shared._Moonlight.Vehicles;
using System;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._Moonlight.Vehicles;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true)]
public sealed partial class VehicleAmmoLoaderComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntProtoId? HardpointType;

    [DataField, AutoNetworkedField]
    public EntProtoId? BulletType;

    [DataField, AutoNetworkedField]
    public TimeSpan LoadDelay = TimeSpan.FromSeconds(1.5);

    [DataField, AutoNetworkedField]
    public float InteractionRange = 2.5f;
}
