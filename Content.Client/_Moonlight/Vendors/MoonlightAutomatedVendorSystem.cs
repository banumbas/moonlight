using Content.Shared._Moonlight.Vendors;
using Robust.Client.GameObjects;
using Robust.Client.Player;

namespace Content.Client._Moonlight.Vendors;

public sealed partial class MoonlightAutomatedVendorSystem : SharedMoonlightAutomatedVendorSystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private IPlayerManager _player = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MoonlightVendorUserComponent, AfterAutoHandleStateEvent>(OnUserCompState);
        SubscribeLocalEvent<MoonlightAutomatedVendorComponent, AfterAutoHandleStateEvent>(OnVendorCompState);
    }

    private void OnUserCompState(Entity<MoonlightVendorUserComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        if (ent.Owner != _player.LocalEntity || !TryComp(ent.Owner, out UserInterfaceUserComponent? user))
            return;

        foreach (var owner in user.OpenInterfaces.Keys)
            RefreshUi(owner);
    }

    private void OnVendorCompState(Entity<MoonlightAutomatedVendorComponent> ent, ref AfterAutoHandleStateEvent args)
    {
        RefreshUi(ent.Owner);
    }

    private void RefreshUi(EntityUid owner)
    {
        if (_ui.TryGetOpenUi<MoonlightAutomatedVendorBui>(owner, MoonlightAutomatedVendorUI.Key, out var bui))
            bui.Refresh();
    }
}
