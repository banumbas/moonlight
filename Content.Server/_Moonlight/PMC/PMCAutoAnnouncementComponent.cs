namespace Content.Server._Moonlight.PMC;

[RegisterComponent, Access(typeof(PMCAutoAnnouncementSystem))]
public sealed partial class PMCAutoAnnouncementComponent : Component
{
    /// <summary>
    /// Delay after the first operative spawns.
    /// </summary>
    [DataField]
    public TimeSpan Delay = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Scheduled announcement time once the first operative has spawned.
    /// </summary>
    public TimeSpan? AnnounceAt;

    [DataField]
    public LocId Sender = "pmc-announcement-sender";

    [DataField]
    public LocId Message = "pmc-announcement-message";

    [DataField]
    public Color Color = Color.White;
}
