// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.GameStates;

namespace Content.Shared.Shuttles.Components;

/// <summary>
/// Adds a pilot-operated firing output to a shuttle console.
/// </summary>
[RegisterComponent, NetworkedComponent]
public sealed partial class FighterShuttleConsoleComponent : Component
{
    public const string FirePort = "SignalFighterConsoleFire";
    public static readonly TimeSpan FirePulseInterval = TimeSpan.FromSeconds(0.1);

    public TimeSpan NextFirePulse;
}
