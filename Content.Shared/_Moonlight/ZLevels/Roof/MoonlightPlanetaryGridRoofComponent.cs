/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

namespace Content.Shared._Moonlight.ZLevels.Roof;

/// <summary>Tracks roof settings to restore when a visiting grid leaves a planetary map.</summary>
[RegisterComponent, UnsavedComponent]
public sealed partial class MoonlightPlanetaryGridRoofComponent : Component
{
    public Color? PreviousImplicitColor;
    public Color? PreviousRoofColor;
    public Dictionary<Vector2i, ulong>? PreviousRoofData;
}
