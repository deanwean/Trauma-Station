using Content.Trauma.Common.Shuttles;

namespace Content.Shared.Shuttles.Components;

public sealed partial class ShuttleComponent
{
    [DataField]
    public InertiaDampeningMode Mode;

    /// <summary>Whether a fighter helm is currently granting reverse thrust to this grid.</summary>
    public bool FighterReverseThrustEnabled;

    /// <summary>Carries the full mobile docking formation when this ship initiates FTL.</summary>
    [DataField]
    public bool DockedFTLCarrier;

    /// <summary>Requires a ship to opt in before contributing thrust or helm inputs to this grid.</summary>
    [DataField]
    public bool RestrictDockedPropulsion;

    /// <summary>Allows this ship to fly in a formation with a grid that restricts propulsion sharing.</summary>
    [DataField]
    public bool AllowRestrictedDockedPropulsion;

    /// <summary>
    /// Contains info about BodyModifiers for all Dampening modes.
    /// </summary>
    [DataField]
    public Dictionary<InertiaDampeningMode, float> DampingModifiers = new()
    {
        [InertiaDampeningMode.Cruise] = 0.0075f,
        [InertiaDampeningMode.Dampen] = 0.25f,
        [InertiaDampeningMode.Anchor] = 2f,
        [InertiaDampeningMode.None] = 0.25f, // Normally unobtainable
    };
}
