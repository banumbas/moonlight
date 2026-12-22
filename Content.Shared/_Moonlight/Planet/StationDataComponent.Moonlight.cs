// Namespace does not match folder structure
#pragma warning disable IDE0130
namespace Content.Shared.Station.Components;

public sealed partial class StationDataComponent
{
    /// <summary>
    /// Grids used for station presence and tracking only. They do not count towards
    /// station size or qualify as FTL destinations or gameplay targets.
    /// </summary>
    [DataField, AutoNetworkedField]
    public HashSet<EntityUid> AuxiliaryGrids = new();
}
