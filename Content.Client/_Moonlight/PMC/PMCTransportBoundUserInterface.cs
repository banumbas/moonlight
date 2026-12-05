using System;
using Content.Shared._Moonlight.PMC;
using Robust.Client.UserInterface;

namespace Content.Client._Moonlight.PMC;

public sealed class PMCTransportBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PMCTransportWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PMCTransportWindow>();
        _window.TransportSelected += transport => SendMessage(new PMCTransportSelectMessage(transport));
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is PMCTransportUiState transport)
            _window?.Update(transport);
    }
}
