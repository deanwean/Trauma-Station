// SPDX-License-Identifier: AGPL-3.0-or-later

using Robust.Shared.Serialization;

namespace Content.Shared.Radiation.Components;

/// <summary>
/// Marks a straight or inside-corner panel mounted on the face of a wall.
/// </summary>
[RegisterComponent]
public sealed partial class LeadShieldingComponent : Component
{
    [DataField]
    public bool Corner;

    /// <summary>
    /// The direction from the wall tile toward the visible side of the panel.
    /// </summary>
    public static Vector2i Facing(Direction direction) => Vector2i.Zero.Offset(direction);

    public static Vector2i RightOf(Vector2i facing) => new(-facing.Y, facing.X);
}

[Serializable, NetSerializable]
public enum LeadShieldingVisuals : byte
{
    LeftCap,
    RightCap,
}
