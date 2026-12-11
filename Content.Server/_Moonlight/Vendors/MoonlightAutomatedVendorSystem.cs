using Content.Shared._Moonlight.Vendors;
using Content.Shared.GameTicking;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.Popups;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server._Moonlight.Vendors;

public sealed partial class MoonlightAutomatedVendorSystem : SharedMoonlightAutomatedVendorSystem
{
    private const string ReturnsContainer = "moonlight-vendor-returns";

    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private EntityQuery<MoonlightVendorIssuedItemComponent> _issuedItemQuery = default!;

    private readonly Dictionary<EntProtoId, int> _sharedStock = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MoonlightAutomatedVendorComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<MoonlightAutomatedVendorComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(OnRoundRestartCleanup);
        Subs.BuiEvents<MoonlightAutomatedVendorComponent>(MoonlightAutomatedVendorUI.Key,
            subs => subs.Event<MoonlightVendorVendBuiMsg>(OnVendMessage));
    }

    private void OnMapInit(Entity<MoonlightAutomatedVendorComponent> vendor, ref MapInitEvent args)
    {
        ApplySharedStock(vendor);
    }

    private void OnRoundRestartCleanup(RoundRestartCleanupEvent args)
    {
        _sharedStock.Clear();
    }

    private void ApplySharedStock(Entity<MoonlightAutomatedVendorComponent> vendor)
    {
        var changed = false;
        foreach (var section in vendor.Comp.Sections)
        {
            foreach (var entry in section.Entries)
            {
                if (!entry.SharedStock || entry.Stock == null ||
                    !_sharedStock.TryGetValue(entry.Id, out var stock) || entry.Stock == stock)
                    continue;

                entry.Stock = stock;
                changed = true;
            }
        }

        if (changed)
            DirtyField(vendor.Owner, vendor.Comp, nameof(MoonlightAutomatedVendorComponent.Sections));
    }

    private void OnVendMessage(Entity<MoonlightAutomatedVendorComponent> vendor, ref MoonlightVendorVendBuiMsg args)
    {
        if (args.Section < 0 || args.Section >= vendor.Comp.Sections.Count)
            return;

        var section = vendor.Comp.Sections[args.Section];
        if (args.Entry < 0 || args.Entry >= section.Entries.Count)
            return;

        TryVend(vendor, args.Actor, section, section.Entries[args.Entry]);
    }

    private void TryVend(
        Entity<MoonlightAutomatedVendorComponent> vendor,
        EntityUid user,
        MoonlightVendorSection section,
        MoonlightVendorEntry entry)
    {
        if (!CanUse(vendor.Comp, user) || !CanVend(vendor.Comp, section, entry, user))
            return;

        var spawnCoords = _transform.GetMoverCoordinates(vendor.Owner);
        var returnable = IsReturnable(vendor.Comp, section, entry);
        var returned = returnable ? FindReturnedItem(vendor.Owner, section, entry) : null;

        if (returned is { } item)
        {
            var container = _containers.GetContainer(vendor, ReturnsContainer);
            if (!_containers.Remove(item, container, destination: spawnCoords))
                return;
        }

        RecordVend(vendor, section, entry);
        RecordVendForUser(vendor.Comp, section, entry, user);
        if (returned is { } existing)
        {
            GiveItem(user, existing, entry.AutoEquip);
        }
        else
        {
            for (var i = 0; i < entry.Spawn; i++)
            {
                var spawned = Spawn(entry.Id, spawnCoords);
                if (returnable)
                {
                    var issued = EnsureComp<MoonlightVendorIssuedItemComponent>(spawned);
                    issued.Vendor = vendor;
                    issued.Section = section.Name;
                    issued.Entry = entry.Id;
                }

                GiveItem(user, spawned, entry.AutoEquip);
                if (entry.AutoEquip)
                {
                    foreach (var content in entry.AutoEquipContents)
                        GiveItem(user, Spawn(content, spawnCoords), true);
                }
            }
        }

        if (vendor.Comp.Sound != null)
            _audio.PlayPvs(vendor.Comp.Sound, vendor);
    }

    private void RecordVend(
        Entity<MoonlightAutomatedVendorComponent> vendor,
        MoonlightVendorSection section,
        MoonlightVendorEntry entry)
    {
        if (section.SharedChoice)
            section.IssuedChoice = entry.Id;

        if (entry.SharedStock && entry.Stock is { } sharedStock)
        {
            _sharedStock[entry.Id] = sharedStock - 1;
            var vendors = AllEntityQuery<MoonlightAutomatedVendorComponent>();
            while (vendors.MoveNext(out var uid, out var component))
                ApplySharedStock((uid, component));
        }
        else if (entry.Stock is { } localStock)
        {
            entry.Stock = localStock - 1;
        }

        if (section.SharedChoice || (entry.Stock != null && !entry.SharedStock))
            DirtyField(vendor.Owner, vendor.Comp, nameof(MoonlightAutomatedVendorComponent.Sections));
    }

    private void GiveItem(EntityUid user, EntityUid item, bool autoEquip)
    {
        if (!autoEquip || !TryAutoEquip(user, item))
            _hands.TryPickupAnyHand(user, item);
    }

    private EntityUid? FindReturnedItem(EntityUid vendor, MoonlightVendorSection section, MoonlightVendorEntry entry)
    {
        if (!_containers.TryGetContainer(vendor, ReturnsContainer, out var returns))
            return null;

        foreach (var item in returns.ContainedEntities)
        {
            if (_issuedItemQuery.TryComp(item, out var issued) &&
                issued.Vendor == vendor && issued.Section == section.Name && issued.Entry == entry.Id)
                return item;
        }

        return null;
    }

    private static bool IsReturnable(MoonlightAutomatedVendorComponent vendor, MoonlightVendorSection section, MoonlightVendorEntry entry)
    {
        return vendor.AcceptReturns &&
               !entry.SharedStock &&
               (section.SharedChoice || entry.Stock != null) &&
               section.TakeOne == null && section.TakeAll == null &&
               entry.Points is not > 0 && entry.Spawn == 1 &&
               (!entry.AutoEquip || entry.AutoEquipContents.Count == 0);
    }

    private void OnInteractUsing(Entity<MoonlightAutomatedVendorComponent> vendor, ref InteractUsingEvent args)
    {
        if (!args.Handled)
            args.Handled = TryReturn(vendor, args.User, args.Used);
    }

    private bool TryReturn(Entity<MoonlightAutomatedVendorComponent> vendor, EntityUid user, EntityUid item)
    {
        if (!vendor.Comp.AcceptReturns ||
            !CanUse(vendor.Comp, user) ||
            _hands.GetActiveItem(user) != item ||
            !_issuedItemQuery.TryComp(item, out var issued) ||
            issued.Vendor != vendor.Owner)
            return false;

        var section = vendor.Comp.Sections.Find(section => section.Name == issued.Section);
        var entry = section?.Entries.Find(entry => entry.Id == issued.Entry);
        if (section == null || entry == null ||
            !IsReturnable(vendor.Comp, section, entry) ||
            (section.SharedChoice && section.IssuedChoice != entry.Id))
            return false;

        var returns = _containers.EnsureContainer<Container>(vendor, ReturnsContainer);
        if (!_containers.Insert(item, returns))
            return false;

        if (section.SharedChoice)
            section.IssuedChoice = null;

        if (entry.Stock is { } stock)
            entry.Stock = stock + 1;

        DirtyField(vendor.Owner, vendor.Comp, nameof(MoonlightAutomatedVendorComponent.Sections));
        _popup.PopupEntity(Loc.GetString("moonlight-vendor-returned"), vendor, user);
        return true;
    }

    private bool TryAutoEquip(EntityUid user, EntityUid item)
    {
        if (!_inventory.TryGetSlots(user, out var slots))
            return false;

        const string idSlot = "id";
        if (_inventory.TryGetSlot(user, idSlot, out _) &&
            !_inventory.TryGetSlotEntity(user, idSlot, out _) &&
            _inventory.TryEquip(user, item, idSlot, silent: true))
            return true;

        foreach (var slot in slots)
        {
            if (slot.Name == idSlot || _inventory.TryGetSlotEntity(user, slot.Name, out _))
                continue;

            if (_inventory.TryEquip(user, item, slot.Name, silent: true))
                return true;
        }

        return false;
    }
}
