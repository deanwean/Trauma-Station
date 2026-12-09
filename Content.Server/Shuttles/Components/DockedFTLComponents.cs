using System.Numerics;
using Robust.Shared.Map;

namespace Content.Server.Shuttles.Components;

[RegisterComponent]
public sealed partial class DockedFTLGroupComponent : Component
{
    public Dictionary<EntityUid, DockedFTLPose> Poses = new();
    public EntityCoordinates Origin;
    public Angle OriginAngle;
}

public readonly record struct DockedFTLPose(Vector2 Offset, Angle Rotation);

[RegisterComponent]
public sealed partial class DockedFTLPassengerComponent : Component;
