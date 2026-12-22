using System.Linq;
using Content.Shared.Station.Components;

namespace Content.Server.Station.Systems;

public sealed partial class StationSystem
{
    private bool TryAddAuxiliaryFragment(EntityUid station, EntityUid source, EntityUid fragment)
    {
        if (!TryComp<StationDataComponent>(station, out var data) || !data.AuxiliaryGrids.Contains(source))
        {
            return false;
        }

        AddAuxiliaryGridToStation(station, fragment, data);
        return true;
    }

    private void RemoveGridMembership(Entity<StationDataComponent> station, EntityUid grid)
    {
        station.Comp.MainGrids.Remove(grid);
        var wasMember = station.Comp.Grids.Remove(grid);
        var wasAuxiliary = station.Comp.AuxiliaryGrids.Remove(grid);
        if (wasMember || wasAuxiliary)
            Dirty(station.Owner, station.Comp);

        if (wasAuxiliary && !TerminatingOrDeleted(grid))
            UpdateTrackersOnGrid(grid, null);
    }

    /// <summary>Registers a grid for station presence without adding it to gameplay targets.</summary>
    public void AddAuxiliaryGridToStation(EntityUid station, EntityUid grid, StationDataComponent? stationData = null)
    {
        if (!Resolve(station, ref stationData))
            return;

        if (!stationData.AuxiliaryGrids.Add(grid))
            return;

        var stationMember = EnsureComp<StationMemberComponent>(grid);
        stationMember.Station = station;
        Dirty(station, stationData);
        Dirty(grid, stationMember);

        // Entities move to a split fragment before it acquires station membership.
        UpdateTrackersOnGrid(grid, station);
    }

    private static IEnumerable<EntityUid> GetStationGrids(StationDataComponent station) =>
        station.Grids.Concat(station.AuxiliaryGrids);

    private static bool IsStationGrid(StationDataComponent station, EntityUid grid)
    {
        return station.Grids.Contains(grid) || station.AuxiliaryGrids.Contains(grid);
    }
}
