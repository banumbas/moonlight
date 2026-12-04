using Robust.Shared.GameStates;

namespace Content.Shared._Moonlight.Station.Components;

/// <summary>Marks a map configured as a Moonlight planetary level.</summary>
[RegisterComponent, NetworkedComponent, UnsavedComponent]
public sealed partial class MoonlightPlanetMapComponent : Component;
