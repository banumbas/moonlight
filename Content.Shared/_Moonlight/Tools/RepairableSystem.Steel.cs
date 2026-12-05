using Content.Shared._Moonlight.Tools;
using Content.Shared._Moonlight.Vehicles;
using Content.Shared.Body.Components;
using Content.Shared.Damage.Components;
using Content.Shared.DoAfter;
using Content.Shared.Tools;
using Robust.Shared.Prototypes;

#pragma warning disable IDE0130 // Extends the shared repair system.
namespace Content.Shared.Repairable;
#pragma warning restore IDE0130

public sealed partial class RepairableSystem
{
    private static readonly ProtoId<ToolQualityPrototype> Welding = "Welding";

    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SteelRepairToolSystem _steelRepair = default!;

    private bool TryStartSteelRepair(
        Entity<RepairableComponent> target,
        Entity<SteelRepairToolComponent> tool,
        EntityUid user,
        float delay)
    {
        if (!CanRepairWithSteel(target, tool))
            return false;

        if (_steelRepair.CanUseSteel(user, tool, target, tool.Comp.SteelCost))
        {
            var args = new DoAfterArgs(EntityManager, user, delay, new RepairDoAfterEvent(), target, target, tool)
            {
                BreakOnMove = true,
                BreakOnDamage = true,
                NeedHand = true,
            };
            _doAfter.TryStartDoAfter(args);
        }

        return true;
    }

    private bool TryFinishSteelRepair(
        Entity<RepairableComponent> target,
        DamageableComponent damageable,
        Entity<SteelRepairToolComponent> tool,
        EntityUid user)
    {
        if (!CanRepairWithSteel(target, tool) || !_steelRepair.TryConsumeSteel(user, tool, target, tool.Comp.SteelCost))
            return false;

        RepairSomeDamage((target, damageable), -tool.Comp.ObjectRepairAmount, user);
        return true;
    }

    private bool CanRepairWithSteel(Entity<RepairableComponent> target, Entity<SteelRepairToolComponent> tool)
        => tool.Comp.ObjectRepairAmount > 0 &&
           target.Comp.QualityNeeded == Welding &&
           !HasComp<BodyComponent>(target) &&
           !HasComp<HardpointIntegrityComponent>(target);
}
