using System.Numerics;
using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics.Joints;

namespace Content.Server.Shuttles.Systems;

public sealed partial class DockingSystem
{
    private bool TryDockMobileShips(Entity<DockingComponent> dockA, Entity<DockingComponent> dockB,
        EntityUid gridA, EntityUid gridB, TransformComponent xformA, TransformComponent xformB)
    {
        if (!_physicsQuery.TryComp(gridA, out var bodyA) || bodyA.BodyType != BodyType.Dynamic ||
            !_physicsQuery.TryComp(gridB, out var bodyB) || bodyB.BodyType != BodyType.Dynamic ||
            !TryComp<ShuttleComponent>(gridA, out var shipA) || !shipA.Enabled ||
            !TryComp<ShuttleComponent>(gridB, out var shipB) || !shipB.Enabled)
            return false;

        var id = dockA.Comp.DockJointId ?? DockingJoint + dockA.Owner;
        var anchorA = xformA.LocalPosition + xformA.LocalRotation.ToWorldVec() / 2f;
        var anchorB = xformB.LocalPosition + xformB.LocalRotation.ToWorldVec() / 2f;
        var lever = Math.Clamp(MathF.Max(Vector2.Distance(bodyA.LocalCenter, anchorA),
            Vector2.Distance(bodyB.LocalCenter, anchorB)) / 2f, 0.5f, 12f);
        var sideA = xformA.LocalRotation.RotateVec(Vector2.UnitX) * lever;
        // Facing ports have opposite tangents in world space.
        var sideB = -xformB.LocalRotation.RotateVec(Vector2.UnitX) * lever;

        // Two point constraints hold the ports flush without comparing wrapped hull angles. The
        // wider anchor spacing on large hulls gives the solver leverage during turns.
        var joint = SetMobileDockJoint(gridA, gridB, id, anchorA - sideA, anchorB - sideB);
        var stabilizer = SetMobileDockJoint(gridA, gridB, id + "-stabilizer", anchorA + sideA, anchorB + sideB);
        dockA.Comp.DockJoint = dockB.Comp.DockJoint = joint;
        dockA.Comp.DockJointId = dockB.Comp.DockJointId = id;
        dockA.Comp.StabilizerJoint = dockB.Comp.StabilizerJoint = stabilizer;
        return true;
    }

    private RevoluteJoint SetMobileDockJoint(EntityUid gridA, EntityUid gridB, string id, Vector2 anchorA, Vector2 anchorB)
    {
        RevoluteJoint joint;
        if (TryComp<JointComponent>(gridA, out var joints) && joints.GetJoints.TryGetValue(id, out var existing))
        {
            if (existing is RevoluteJoint revolute)
                joint = revolute;
            else
            {
                _jointSystem.RemoveJoint(existing);
                joint = _jointSystem.CreateRevoluteJoint(gridA, gridB, id);
            }
        }
        else
        {
            joint = _jointSystem.CreateRevoluteJoint(gridA, gridB, id);
        }

        joint.LocalAnchorA = anchorA;
        joint.LocalAnchorB = anchorB;
        joint.CollideConnected = false;
        return joint;
    }
}
