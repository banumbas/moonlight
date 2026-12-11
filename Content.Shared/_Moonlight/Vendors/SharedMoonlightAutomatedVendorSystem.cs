using Content.Shared.UserInterface;
using Content.Shared.Whitelist;

namespace Content.Shared._Moonlight.Vendors;

public abstract partial class SharedMoonlightAutomatedVendorSystem : EntitySystem
{
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private EntityQuery<MoonlightVendorUserComponent> _userQuery = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<MoonlightAutomatedVendorComponent, ActivatableUIOpenAttemptEvent>(OnOpenAttempt);
    }

    private void OnOpenAttempt(Entity<MoonlightAutomatedVendorComponent> ent, ref ActivatableUIOpenAttemptEvent args)
    {
        if (!CanUse(ent.Comp, args.User))
            args.Cancel();
    }

    protected bool CanUse(MoonlightAutomatedVendorComponent vendor, EntityUid user)
    {
        return vendor.UserWhitelist == null || _whitelist.IsWhitelistPass(vendor.UserWhitelist, user);
    }

    public int GetPoints(MoonlightAutomatedVendorComponent vendor, EntityUid user)
    {
        if (!_userQuery.TryComp(user, out var account))
            return 0;

        return vendor.PointsType == null
            ? account.Points
            : account.ExtraPoints?.GetValueOrDefault(vendor.PointsType) ?? 0;
    }

    public bool CanVend(
        MoonlightAutomatedVendorComponent vendor,
        MoonlightVendorSection section,
        MoonlightVendorEntry entry,
        EntityUid user)
    {
        if (entry.Stock is <= 0 ||
            (section.SharedChoice && section.IssuedChoice != null) ||
            (entry.Points is > 0 && GetPoints(vendor, user) < entry.Points.Value))
            return false;

        if (section.TakeOne == null && section.TakeAll == null)
            return true;

        return _userQuery.TryComp(user, out var account) &&
            (section.TakeOne == null || !account.TakeOne.Contains(section.TakeOne)) &&
            (section.TakeAll == null || !account.TakeAll.Contains((section.TakeAll, entry.Id.Id)));
    }

    protected void RecordVendForUser(
        MoonlightAutomatedVendorComponent vendor,
        MoonlightVendorSection section,
        MoonlightVendorEntry entry,
        EntityUid user)
    {
        if (!_userQuery.TryComp(user, out var account))
            return;

        if (entry.Points is > 0)
        {
            if (vendor.PointsType is { } pointsType)
            {
                account.ExtraPoints ??= new();
                account.ExtraPoints[pointsType] = account.ExtraPoints.GetValueOrDefault(pointsType) - entry.Points.Value;
            }
            else
                account.Points -= entry.Points.Value;
        }

        if (section.TakeOne is { } takeOne)
            account.TakeOne.Add(takeOne);

        if (section.TakeAll is { } takeAll)
            account.TakeAll.Add((takeAll, entry.Id.Id));

        if (entry.Points is > 0 || section.TakeOne != null || section.TakeAll != null)
            Dirty(user, account);
    }
}
