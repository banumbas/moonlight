using System.Numerics;
using Content.Shared._Moonlight.Station.Components;
using Robust.Client.GameObjects;
using Robust.Shared.Map;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Client._Starlight.Audio;

public sealed partial class VacuumHearingSystem
{
    // Applies map-specific vacuum settings and handles the sound paths through Z-level openings.
    [Dependency] private EntityQuery<MoonlightPlanetMapComponent> _planetMapQuery = default!;

    private bool _vacuumEnabled = true;

    private void InitializeMoonlight()
    {
        UpdatesAfter.Add(typeof(EyeSystem));
    }

    internal float GetProjectedOcclusion(
        MapCoordinates listener,
        Vector2 delta,
        float distance,
        MapCoordinates opening,
        bool sourceInOpenSpace)
    {
        SourceInfo? source = null;
        if (_vacuumEnabled)
        {
            EntityUid? grid = null;
            if (!sourceInOpenSpace && _listenerGrounded && ListenerMuffleValue > 0f &&
                _maps.TryFindGridAt(opening, out var gridUid, out _))
            {
                grid = gridUid;
            }

            source = new SourceInfo(opening, sourceInOpenSpace, grid);
        }

        return CalculateOcclusion(listener, delta, distance, null, source);
    }

    private void UpdateMoonlightVacuumSettings()
    {
        var listenerMap = _audio.GetListenerCoordinates().MapId;
        _vacuumEnabled = !_planetMapQuery.HasComp(_maps.GetMapOrInvalid(listenerMap));
        if (!_vacuumEnabled)
            ListenerMuffleValue = 0f;
    }

    private float GetOcclusion(MapCoordinates listener, Vector2 delta, float distance, EntityUid? ignoredEnt)
    {
        var source = _vacuumEnabled ? FindSource(listener.MapId, listener.Position + delta) : null;
        return CalculateOcclusion(listener, delta, distance, ignoredEnt, source);
    }
}
