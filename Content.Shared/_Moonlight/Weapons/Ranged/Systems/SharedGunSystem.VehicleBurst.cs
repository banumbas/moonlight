using Content.Shared._Moonlight.Vehicles;
using Content.Shared.Weapons.Ranged.Components;

#pragma warning disable IDE0130 // Extends the shared gun system.
namespace Content.Shared.Weapons.Ranged.Systems;
#pragma warning restore IDE0130

public abstract partial class SharedGunSystem
{
    [Dependency] private VehicleTopologySystem _vehicleTopology = default!;

    protected bool HandleVehicleBurst(Entity<GunComponent> gun)
    {
        if (gun.Comp.VehicleBurstShooter is not { } shooter)
            return false;

        if (TerminatingOrDeleted(shooter) ||
            !_vehicleTopology.TryGetVehicle(gun, out var vehicle) ||
            (shooter != vehicle && (!TryGetGun(shooter, out var selected) || selected.Owner != gun.Owner)) ||
            !ContinueBurst(shooter, gun))
        {
            SetBurst(gun, false, 0);
        }

        return true;
    }
}
