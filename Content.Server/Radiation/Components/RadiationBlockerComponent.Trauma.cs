// SPDX-License-Identifier: AGPL-3.0-or-later

namespace Content.Server.Radiation.Components;

public sealed partial class RadiationBlockerComponent
{
    /// <summary>
    ///     Stops radiation rays that travel through the tile while this blocker is enabled and anchored.
    /// </summary>
    [DataField]
    public bool BlocksAllRadiation;
}
