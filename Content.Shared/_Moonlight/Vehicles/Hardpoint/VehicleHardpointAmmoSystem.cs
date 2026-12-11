using System;
using System.Collections.Generic;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Prototypes;

namespace Content.Shared._Moonlight.Vehicles;

public readonly record struct VehicleAmmoSlotState(
    int SlotIndex,
    int Rounds,
    int Capacity);

public readonly record struct VehicleAmmoChangedEvent(EntityUid AmmoProvider);

public sealed partial class VehicleHardpointAmmoSystem : EntitySystem
{
    [Dependency] private SharedGunSystem _gun = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<VehicleHardpointAmmoComponent, TakeAmmoEvent>(OnTakeAmmo, after: new[] { typeof(SharedGunSystem) });
        SubscribeLocalEvent<VehicleHardpointAmmoComponent, OnEmptyGunShotEvent>(OnEmptyGunShot);
    }

    private void OnTakeAmmo(Entity<VehicleHardpointAmmoComponent> ent, ref TakeAmmoEvent args)
    {
        if (!TryComp(ent.Owner, out BallisticAmmoProviderComponent? ammo))
            return;

        if (!NormalizeAmmoQueue(ent, ammo) && args.Ammo.Count > 0)
            RaiseAmmoChanged(ent);
    }

    private void OnEmptyGunShot(Entity<VehicleHardpointAmmoComponent> ent, ref OnEmptyGunShotEvent args)
    {
        if (!TryComp(ent.Owner, out BallisticAmmoProviderComponent? ammo))
            return;

        if (ammo.Count > 0)
            return;

        NormalizeAmmoQueue(ent, ammo);
    }

    public bool NormalizeAmmoQueue(Entity<VehicleHardpointAmmoComponent> ent, BallisticAmmoProviderComponent ammo)
    {
        if (ammo.Count > 0)
            return false;

        return TryChamberNextMagazine(ent, ammo);
    }

    public bool TryChamberNextMagazine(Entity<VehicleHardpointAmmoComponent> ent, BallisticAmmoProviderComponent ammo)
    {
        if (ent.Comp.AmmoTypes.Count != 0 || ammo.Count != 0)
            return false;

        var magazineSize = GetMagazineSize(ent.Comp, ammo);
        var slots = GetStoredRoundSlots(ent.Comp, magazineSize);
        var reserveSlot = -1;
        for (var i = 0; i < slots.Count; i++)
        {
            if (slots[i] <= 0)
                continue;

            reserveSlot = i;
            break;
        }

        if (reserveSlot < 0)
            return false;

        var chamberSize = Math.Min(magazineSize, slots[reserveSlot]);
        var updatedSlots = new int[slots.Count];
        for (var i = 0; i < slots.Count; i++)
            updatedSlots[i] = slots[i];

        updatedSlots[reserveSlot] -= chamberSize;
        CompactStoredRoundSlots(ent, updatedSlots, magazineSize);

        _gun.SetBallisticUnspawned((ent.Owner, ammo), chamberSize);
        RaiseAmmoChanged(ent.Owner);
        return true;
    }

    public List<VehicleAmmoSlotState> GetAmmoQueueSlots(
        VehicleHardpointAmmoComponent hardpointAmmo,
        BallisticAmmoProviderComponent ammo)
    {
        var magazineSize = GetMagazineSize(hardpointAmmo, ammo);
        var readyCapacity = GetReadyCapacity(hardpointAmmo, ammo);
        var entries = new List<VehicleAmmoSlotState>(Math.Max(1, hardpointAmmo.MaxStoredMagazines));
        entries.Add(new VehicleAmmoSlotState(
            0,
            Math.Clamp(ammo.Count, 0, readyCapacity),
            readyCapacity));

        var reserveSlots = GetStoredRoundSlots(hardpointAmmo, magazineSize);
        for (var i = 0; i < reserveSlots.Count; i++)
        {
            entries.Add(new VehicleAmmoSlotState(
                i + 1,
                reserveSlots[i],
                magazineSize));
        }

        return entries;
    }

    public int GetLoadAmount(
        Entity<VehicleHardpointAmmoComponent> ent,
        BallisticAmmoProviderComponent ammo,
        int ammoSlot,
        EntProtoId boxType,
        int availableRounds)
    {
        if (ammoSlot < 0 || availableRounds <= 0)
            return 0;

        var hardpointAmmo = ent.Comp;
        if (!AcceptsAmmoBox(ent, boxType))
            return 0;

        var magazineSize = GetMagazineSize(hardpointAmmo, ammo);
        if (ammoSlot == 0)
        {
            var readyCapacity = GetReadyCapacity(hardpointAmmo, ammo);
            return Math.Clamp(readyCapacity - ammo.Count, 0, availableRounds);
        }

        var reserveSlot = ammoSlot - 1;
        if (reserveSlot >= GetMaxStoredRoundSlots(hardpointAmmo))
            return 0;

        var storedRounds = GetStoredSlotRounds(hardpointAmmo, reserveSlot, magazineSize);
        if (storedRounds > 0 && GetAmmoBoxType(ent, ammo, ammoSlot) != boxType)
            return 0;

        var reserveSpace = magazineSize - storedRounds;
        return reserveSpace <= 0 ? 0 : Math.Min(availableRounds, reserveSpace);
    }

    public int GetUnloadAmount(
        VehicleHardpointAmmoComponent hardpointAmmo,
        BallisticAmmoProviderComponent ammo,
        int ammoSlot)
    {
        if (ammoSlot < 0)
            return 0;

        var magazineSize = GetMagazineSize(hardpointAmmo, ammo);
        if (ammoSlot == 0)
            return hardpointAmmo.AmmoTypes.Count > 0 ? ammo.Count : Math.Min(ammo.Count, ammo.UnspawnedCount);

        var reserveSlot = ammoSlot - 1;
        if (reserveSlot >= GetMaxStoredRoundSlots(hardpointAmmo))
            return 0;

        return GetStoredSlotRounds(hardpointAmmo, reserveSlot, magazineSize);
    }

    public bool AcceptsAmmoBox(Entity<VehicleHardpointAmmoComponent> ent, EntProtoId boxType)
        => ent.Comp.AmmoTypes.Count > 0
            ? ent.Comp.AmmoTypes.ContainsKey(boxType)
            : CompOrNull<RefillableByBulletBoxComponent>(ent)?.BulletType == boxType;

    public EntProtoId? GetAmmoBoxType(
        Entity<VehicleHardpointAmmoComponent> ent,
        BallisticAmmoProviderComponent ammo,
        int ammoSlot)
    {
        if (ammoSlot > 0 && ent.Comp.ReserveAmmoTypes.TryGetValue(ammoSlot - 1, out var storedType))
            return storedType;

        if (ammoSlot == 0 && ent.Comp.AmmoTypes.Count > 0 && ammo.Entities.Count > 0 &&
            Exists(ammo.Entities[^1]) && MetaData(ammo.Entities[^1]).EntityPrototype is { } cartridge)
        {
            foreach (var (boxType, roundType) in ent.Comp.AmmoTypes)
            {
                if (roundType == cartridge.ID)
                    return boxType;
            }

            return null;
        }

        return CompOrNull<RefillableByBulletBoxComponent>(ent)?.BulletType;
    }

    public bool CanChamberFromSlot(Entity<VehicleHardpointAmmoComponent> ent, BallisticAmmoProviderComponent ammo, int ammoSlot)
        => ent.Comp.AmmoTypes.Count > 0 && ammo.Count == 0 && ammoSlot > 0 &&
           GetUnloadAmount(ent.Comp, ammo, ammoSlot) > 0;

    public bool TryChamberFromSlot(Entity<VehicleHardpointAmmoComponent> ent, BallisticAmmoProviderComponent ammo, int ammoSlot)
    {
        if (!CanChamberFromSlot(ent, ammo, ammoSlot) ||
            GetAmmoBoxType(ent, ammo, ammoSlot) is not { } boxType ||
            !ent.Comp.AmmoTypes.TryGetValue(boxType, out var cartridge) ||
            !TryInsertCartridge(ent, ammo, cartridge))
            return false;

        var rounds = GetUnloadAmount(ent.Comp, ammo, ammoSlot);
        SetStoredSlotRounds(ent, ammoSlot - 1, rounds - 1, GetMagazineSize(ent.Comp, ammo));
        return true;
    }

    private bool TryInsertCartridge(EntityUid gun, BallisticAmmoProviderComponent ammo, EntProtoId cartridge)
    {
        var round = Spawn(cartridge, Transform(gun).Coordinates);
        if (_gun.TryBallisticInsert((gun, ammo), round, null))
            return true;

        Del(round);
        return false;
    }

    public bool TryLoadIntoSlot(
        Entity<VehicleHardpointAmmoComponent> ent,
        BallisticAmmoProviderComponent ammo,
        int ammoSlot,
        EntProtoId boxType,
        int rounds)
    {
        var amount = GetLoadAmount(ent, ammo, ammoSlot, boxType, rounds);
        if (amount <= 0)
            return false;

        var magazineSize = GetMagazineSize(ent.Comp, ammo);
        if (ammoSlot == 0)
        {
            if (ent.Comp.AmmoTypes.TryGetValue(boxType, out var cartridge))
            {
                if (!TryInsertCartridge(ent, ammo, cartridge))
                    return false;
            }
            else
            {
                _gun.SetBallisticUnspawned((ent.Owner, ammo), ammo.UnspawnedCount + amount);
            }

            RaiseAmmoChanged(ent.Owner);
        }
        else
        {
            var reserveSlot = ammoSlot - 1;
            var storedRounds = GetStoredSlotRounds(ent.Comp, reserveSlot, magazineSize);
            if (ent.Comp.AmmoTypes.Count > 0)
                ent.Comp.ReserveAmmoTypes[reserveSlot] = boxType;

            SetStoredSlotRounds(ent, reserveSlot, storedRounds + amount, magazineSize);
        }

        return true;
    }

    public int TryUnloadFromSlot(
        Entity<VehicleHardpointAmmoComponent> ent,
        BallisticAmmoProviderComponent ammo,
        int ammoSlot,
        int maxRounds)
    {
        var amount = Math.Min(GetUnloadAmount(ent.Comp, ammo, ammoSlot), Math.Max(0, maxRounds));
        if (amount <= 0)
            return 0;

        var magazineSize = GetMagazineSize(ent.Comp, ammo);
        if (ammoSlot == 0)
        {
            if (ent.Comp.AmmoTypes.Count > 0 && ammo.Entities.Count > 0)
            {
                var eject = new TakeAmmoEvent(amount, [], Transform(ent).Coordinates, null);
                RaiseLocalEvent(ent, eject);
                var recovered = 0;
                foreach (var (round, shootable) in eject.Ammo)
                {
                    if (round is not { } uid || shootable is not CartridgeAmmoComponent { Spent: false })
                        continue;

                    QueueDel(uid);
                    recovered++;
                }

                return recovered;
            }

            _gun.SetBallisticUnspawned((ent.Owner, ammo), ammo.UnspawnedCount - amount);
            NormalizeAmmoQueue(ent, ammo);
            RaiseAmmoChanged(ent.Owner);
        }
        else
        {
            var reserveSlot = ammoSlot - 1;
            var storedRounds = GetStoredSlotRounds(ent.Comp, reserveSlot, magazineSize);
            SetStoredSlotRounds(ent, reserveSlot, storedRounds - amount, magazineSize);
        }

        return amount;
    }

    public int GetMagazineSize(VehicleHardpointAmmoComponent hardpointAmmo, BallisticAmmoProviderComponent ammo)
    {
        var magazineSize = Math.Max(1, hardpointAmmo.MagazineSize);
        var capacity = Math.Max(1, ammo.Capacity);
        return hardpointAmmo.AmmoTypes.Count == 0 ? Math.Min(magazineSize, capacity) : magazineSize;
    }

    public int GetReadyCapacity(VehicleHardpointAmmoComponent hardpointAmmo, BallisticAmmoProviderComponent ammo)
        => hardpointAmmo.AmmoTypes.Count == 0 ? GetMagazineSize(hardpointAmmo, ammo) : 1;

    public int GetStoredRounds(VehicleHardpointAmmoComponent hardpointAmmo, int magazineSize)
    {
        if (hardpointAmmo.StoredRoundSlots.Count > 0)
        {
            var total = 0;
            var slots = Math.Min(hardpointAmmo.StoredRoundSlots.Count, GetMaxStoredRoundSlots(hardpointAmmo));
            for (var i = 0; i < slots; i++)
                total += Math.Clamp(hardpointAmmo.StoredRoundSlots[i], 0, Math.Max(1, magazineSize));

            return total;
        }

        return GetStoredRoundsFallback(hardpointAmmo, magazineSize);
    }

    public int GetMaxStoredRounds(VehicleHardpointAmmoComponent hardpointAmmo, int magazineSize)
    {
        return GetMaxStoredRoundSlots(hardpointAmmo) * Math.Max(1, magazineSize);
    }

    public int GetMaxStoredRoundSlots(VehicleHardpointAmmoComponent hardpointAmmo)
    {
        return Math.Max(0, hardpointAmmo.MaxStoredMagazines - 1);
    }

    public IReadOnlyList<int> GetStoredRoundSlots(VehicleHardpointAmmoComponent hardpointAmmo, int magazineSize)
    {
        var maxSlots = GetMaxStoredRoundSlots(hardpointAmmo);
        var capacity = Math.Max(1, magazineSize);
        var slots = new int[maxSlots];

        if (hardpointAmmo.StoredRoundSlots.Count > 0)
        {
            var copy = Math.Min(maxSlots, hardpointAmmo.StoredRoundSlots.Count);
            for (var i = 0; i < copy; i++)
                slots[i] = Math.Clamp(hardpointAmmo.StoredRoundSlots[i], 0, capacity);

            return slots;
        }

        var remaining = Math.Clamp(GetStoredRoundsFallback(hardpointAmmo, magazineSize), 0, maxSlots * capacity);
        for (var i = 0; i < maxSlots && remaining > 0; i++)
        {
            slots[i] = Math.Min(capacity, remaining);
            remaining -= slots[i];
        }

        return slots;
    }

    public int GetStoredSlotRounds(VehicleHardpointAmmoComponent hardpointAmmo, int reserveSlot, int magazineSize)
    {
        var slots = GetStoredRoundSlots(hardpointAmmo, magazineSize);
        return reserveSlot < 0 || reserveSlot >= slots.Count ? 0 : slots[reserveSlot];
    }

    public void SetStoredRounds(Entity<VehicleHardpointAmmoComponent> ent, int rounds, int magazineSize)
    {
        var maxRounds = GetMaxStoredRounds(ent.Comp, magazineSize);
        var capacity = Math.Max(1, magazineSize);
        var remaining = Math.Clamp(rounds, 0, maxRounds);
        ent.Comp.StoredRoundSlots.Clear();
        ent.Comp.ReserveAmmoTypes.Clear();

        for (var i = 0; i < GetMaxStoredRoundSlots(ent.Comp); i++)
        {
            var slotRounds = Math.Min(capacity, remaining);
            ent.Comp.StoredRoundSlots.Add(slotRounds);
            remaining -= slotRounds;
        }

        UpdateStoredRoundTotals(ent.Comp, capacity);
        Dirty(ent);
        RaiseAmmoChanged(ent.Owner);
    }

    public void SetStoredSlotRounds(Entity<VehicleHardpointAmmoComponent> ent, int reserveSlot, int rounds, int magazineSize)
    {
        var maxSlots = GetMaxStoredRoundSlots(ent.Comp);
        if (reserveSlot < 0 || reserveSlot >= maxSlots)
            return;

        var capacity = Math.Max(1, magazineSize);
        var slots = GetStoredRoundSlots(ent.Comp, capacity);
        if (rounds <= 0)
            ent.Comp.ReserveAmmoTypes.Remove(reserveSlot);

        ent.Comp.StoredRoundSlots.Clear();
        for (var i = 0; i < maxSlots; i++)
        {
            var slotRounds = i < slots.Count ? slots[i] : 0;
            if (i == reserveSlot)
                slotRounds = rounds;

            ent.Comp.StoredRoundSlots.Add(Math.Clamp(slotRounds, 0, capacity));
        }

        UpdateStoredRoundTotals(ent.Comp, capacity);
        Dirty(ent);
        RaiseAmmoChanged(ent.Owner);
    }

    private static int GetStoredRoundsFallback(VehicleHardpointAmmoComponent hardpointAmmo, int magazineSize)
    {
        if (hardpointAmmo.StoredRounds > 0)
            return hardpointAmmo.StoredRounds;

        return Math.Max(0, hardpointAmmo.StoredMagazines) * Math.Max(1, magazineSize);
    }

    private void CompactStoredRoundSlots(Entity<VehicleHardpointAmmoComponent> ent, IReadOnlyList<int> slots, int magazineSize)
    {
        var maxSlots = GetMaxStoredRoundSlots(ent.Comp);
        var capacity = Math.Max(1, magazineSize);
        ent.Comp.StoredRoundSlots.Clear();

        foreach (var rounds in slots)
        {
            if (ent.Comp.StoredRoundSlots.Count >= maxSlots)
                break;

            var clamped = Math.Clamp(rounds, 0, capacity);
            if (clamped <= 0)
                continue;

            ent.Comp.StoredRoundSlots.Add(clamped);
        }

        while (ent.Comp.StoredRoundSlots.Count < maxSlots)
            ent.Comp.StoredRoundSlots.Add(0);

        UpdateStoredRoundTotals(ent.Comp, capacity);
        Dirty(ent);
        RaiseAmmoChanged(ent.Owner);
    }

    private void RaiseAmmoChanged(EntityUid ammoProvider)
    {
        var ev = new VehicleAmmoChangedEvent(ammoProvider);
        RaiseLocalEvent(ammoProvider, ev, broadcast: true);
    }

    private static void UpdateStoredRoundTotals(VehicleHardpointAmmoComponent hardpointAmmo, int magazineSize)
    {
        var total = 0;
        foreach (var rounds in hardpointAmmo.StoredRoundSlots)
            total += Math.Clamp(rounds, 0, magazineSize);

        hardpointAmmo.StoredRounds = total;
        hardpointAmmo.StoredMagazines = total / Math.Max(1, magazineSize);
    }
}
