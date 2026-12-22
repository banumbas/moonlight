using Content.Server.Shuttles.Systems;
using Content.Shared._Moonlight.Planet;
using Content.Shared._Moonlight.ZLevels.Roof;
using Content.Shared.Gravity;
using Content.Shared.Shuttles.Components;
using Robust.Server.Physics;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server._Moonlight.Planet;

/// <summary>Preserves planetary grid settings on split.</summary>
public sealed partial class MoonlightPlanetGridSystem : EntitySystem
{
    [Dependency] private MoonlightPlanetSystem _planet = default!;
    [Dependency] private ShuttleSystem _shuttle = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GridSplitEvent>(OnGridSplit);
    }

    private void OnGridSplit(ref GridSplitEvent ev)
    {
        var mapUid = Transform(ev.Grid).MapUid;
        if (!_planet.IsPlanetMap(mapUid))
            return;

        TryComp<GravityComponent>(ev.Grid, out var sourceGravity);
        var mapHasGravity = TryComp<GravityComponent>(mapUid, out var mapGravity) && mapGravity.Enabled;
        var permanentlyFixed = HasComp<MoonlightFixedGridComponent>(ev.Grid);
        var sourceIsStatic = TryComp<PhysicsComponent>(ev.Grid, out var sourceBody) && sourceBody.BodyType == BodyType.Static;
        var sourceHasZRoof = HasComp<MoonlightZLevelRoofComponent>(ev.Grid);

        foreach (var gridUid in ev.NewGrids)
        {
            if (sourceGravity is { Inherent: true })
            {
                var gravity = EnsureComp<GravityComponent>(gridUid);
                var gravityChanged = gravity.Enabled != sourceGravity.Enabled;
                gravity.Inherent = true;
                gravity.Enabled = sourceGravity.Enabled;
                gravity.GravityShakeSound = sourceGravity.GravityShakeSound;
                Dirty(gridUid, gravity);

                if (gravityChanged && !mapHasGravity)
                {
                    var changed = new GravityChangedEvent(gridUid, gravity.Enabled);
                    RaiseLocalEvent(gridUid, ref changed, true);
                }
            }

            if (sourceHasZRoof)
                EnsureComp<MoonlightZLevelRoofComponent>(gridUid);

            if (permanentlyFixed)
                EnsureComp<MoonlightFixedGridComponent>(gridUid);
            else if (!sourceIsStatic)
                continue;

            var shuttle = EnsureComp<ShuttleComponent>(gridUid);
            shuttle.Enabled = false;
            Dirty(gridUid, shuttle);
            _shuttle.Disable(gridUid);
        }
    }
}
