using Content.Shared.Hands.EntitySystems;
using Content.Shared.Popups;
using Content.Shared.Stacks;
using Robust.Shared.Prototypes;

namespace Content.Shared._Moonlight.Tools;

public sealed partial class SteelRepairToolSystem : EntitySystem
{
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedStackSystem _stacks = default!;

    private static readonly ProtoId<StackPrototype> Steel = "Steel";

    public bool CanUseSteel(EntityUid user, EntityUid tool, EntityUid target, int cost)
        => TryGetSteel(user, tool, target, cost, out _);

    public bool TryConsumeSteel(EntityUid user, EntityUid tool, EntityUid target, int cost)
        => TryGetSteel(user, tool, target, cost, out var steel) && _stacks.TryUse(steel.AsNullable(), cost);

    private bool TryGetSteel(EntityUid user, EntityUid tool, EntityUid target, int cost, out Entity<StackComponent> steel)
    {
        steel = default;
        if (cost <= 0 || !_hands.IsHolding(user, tool))
            return false;

        foreach (var held in _hands.EnumerateHeld(user))
        {
            if (!TryComp(held, out StackComponent? stack) || stack.StackTypeId != Steel ||
                (!stack.Unlimited && stack.Count < cost))
                continue;

            steel = (held, stack);
            return true;
        }

        _popup.PopupClient(Loc.GetString("steel-repair-need-steel", ("count", cost)), target, user);
        return false;
    }
}
