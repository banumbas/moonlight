using Content.Shared._Moonlight.Vehicles;
using Content.Shared._Moonlight.Weapons.Ranged.Components;
using Content.Shared.Containers.ItemSlots;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.Server._Moonlight.Vehicles;

public sealed partial class VehicleFlamerTankSlotsSystem : EntitySystem
{
    [Dependency] private ItemSlotsSystem _itemSlots = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<VehicleFlamerTankSlotsComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(Entity<VehicleFlamerTankSlotsComponent> ent, ref MapInitEvent args)
    {
        if (!TryComp(ent, out FlamerAmmoProviderComponent? flamerAmmo))
            return;

        for (var i = 0; i < ent.Comp.MaxTanks; i++)
        {
            var slotId = VehicleFlamerTankSlotsComponent.GetSlotId(flamerAmmo.SlotId, i);
            var slot = new ItemSlot { Name = i == 0 ? "Tank" : "Spare Tank" };
            _itemSlots.AddItemSlot(ent, slotId, slot);

            if (ent.Comp.StartingItem is { } startingItem)
            {
                var spawned = Spawn(startingItem, new EntityCoordinates(ent, default));
                _itemSlots.TryInsert(ent, slotId, spawned, null);
            }
        }
    }
}
