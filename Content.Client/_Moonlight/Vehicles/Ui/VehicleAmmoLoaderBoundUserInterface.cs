using System;
using Content.Shared._Moonlight.Vehicles;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;

namespace Content.Client._Moonlight.Vehicles.Ui;

public sealed class VehicleAmmoLoaderBoundUserInterface : BoundUserInterface
{
    private VehicleAmmoLoaderMenu? _menu;

    public VehicleAmmoLoaderBoundUserInterface(EntityUid owner, Enum uiKey) : base(owner, uiKey)
    {
    }

    protected override void Open()
    {
        base.Open();

        _menu = new VehicleAmmoLoaderMenu();
        _menu.OnClose += Close;

        if (EntMan.TryGetComponent(Owner, out MetaDataComponent? metadata))
            _menu.Title = metadata.EntityName;

        _menu.OnSlotSelected += (slotPath, ammoSlot, action) =>
            SendMessage(new VehicleAmmoLoaderSelectMessage(slotPath, ammoSlot, action));
        _menu.OpenCentered();
        SendMessage(new VehicleAmmoLoaderRequestStateMessage());
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (!disposing)
            return;

        if (_menu != null)
            _menu.OnClose -= Close;

        _menu?.Dispose();
        _menu = null;
    }

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        base.ReceiveMessage(message);
        if (message is not VehicleAmmoLoaderStateMessage update)
            return;

        _menu?.Update(update.State);
    }
}
