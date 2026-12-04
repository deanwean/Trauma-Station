using Content.Server.Radiation.Systems;

namespace Content.Server.Radiation.Components;

/// <summary>
///     Grid component that stores radiation resistance of <see cref="RadiationBlockerComponent"/> per tile.
/// </summary>
[RegisterComponent]
[Access(typeof(RadiationSystem), Other = AccessPermissions.ReadExecute)]
public sealed partial class RadiationGridResistanceComponent : Component
{
    /// <summary>
    ///     Combined radiation resistance and number of complete blockers per tile.
    /// </summary>
    public readonly Dictionary<Vector2i, (float Resistance, int FullBlockers)> ResistancePerTile = new(); // Trauma - support complete blockers
}
