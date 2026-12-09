using System.Numerics;
using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.Server.Physics.Controllers;

public sealed partial class MoverController
{
    private const float DockedMaxTurnSpeed = 1.25f;
    private const float DockedMaxTurnAcceleration = 1.5f;

    private static readonly DirectionFlag[] DockedThrustDirections =
        [DirectionFlag.South, DirectionFlag.East, DirectionFlag.North, DirectionFlag.West];

    private static readonly Vector2[] DockedThrustVectors =
        [-Vector2.UnitY, Vector2.UnitX, Vector2.UnitY, -Vector2.UnitX];

    private readonly List<(EntityUid Grid, EntityUid Neighbor)> _dockedLinks = new();
    private readonly HashSet<EntityUid> _visitedDocks = new();
    private readonly List<EntityUid> _dockedGrids = new();
    private readonly List<DockedBody> _dockedBodies = new();
    private readonly HashSet<EntityUid> _dockedPiloted = new();
    private readonly HashSet<EntityUid> _previousDockedPiloted = new();

    private readonly record struct DockedBody(EntityUid Uid, ShuttleComponent Shuttle, PhysicsComponent Body,
        Vector2 Center, Angle Rotation, float Inertia);

    private void HandleDockedShuttleMovement(float frameTime)
    {
        _dockedPiloted.Clear();
        _visitedDocks.Clear();

        if (_shuttlePilots.Count > 0)
        {
            _dockedLinks.Clear();

            var query = EntityQueryEnumerator<DockingComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var dock, out var xform))
            {
                if (xform.GridUid is not { } grid || dock.DockJoint == null ||
                    !TryComp<DockingComponent>(dock.DockedWith, out var otherDock) || otherDock.DockedWith != uid ||
                    !XformQuery.TryComp(dock.DockedWith, out var otherXform) || otherXform.MapID != xform.MapID ||
                    otherXform.GridUid is not { } otherGrid || otherGrid == grid)
                    continue;

                _dockedLinks.Add((grid, otherGrid));
            }

            foreach (var grid in _shuttlePilots.Keys)
            {
                if (!_visitedDocks.Add(grid))
                    continue;

                _dockedGrids.Clear();
                _dockedGrids.Add(grid);
                for (var i = 0; i < _dockedGrids.Count; i++)
                {
                    foreach (var (from, member) in _dockedLinks)
                    {
                        if (from == _dockedGrids[i] && _visitedDocks.Add(member))
                            _dockedGrids.Add(member);
                    }
                }

                if (_dockedGrids.Count > 1 && TryCollectDockedBodies())
                    DriveDockedShuttles(frameTime);
            }
        }

        foreach (var uid in _previousDockedPiloted)
        {
            if (_dockedPiloted.Contains(uid) || !_shuttleQuery.TryComp(uid, out var shuttle) || CanPilot(uid))
                continue;

            _thruster.DisableLinearThrusters(shuttle);
            _thruster.SetAngularThrustVisualState(shuttle, false);
            if (PhysicsQuery.TryComp(uid, out var body))
                PhysicsSystem.SetSleepingAllowed(uid, body, true);
        }

        _previousDockedPiloted.Clear();
        _previousDockedPiloted.UnionWith(_dockedPiloted);
    }

    private bool TryCollectDockedBodies()
    {
        _dockedBodies.Clear();
        foreach (var uid in _dockedGrids)
        {
            // Fixed berths and any grids that cannot be piloted retain the original docking behavior.
            if (Paused(uid) || (FTLQuery.TryComp(uid, out var ftl) && ftl.State != FTLState.Cooldown) ||
                !_shuttleQuery.TryComp(uid, out var shuttle) || !shuttle.Enabled ||
                !PhysicsQuery.TryComp(uid, out var body) || body.BodyType != BodyType.Dynamic || body.InvMass <= 0f ||
                body.InvI <= 0f || !XformQuery.TryComp(uid, out var xform))
                return false;

            var center = Vector2.Transform(body.LocalCenter, TransformSystem.GetWorldMatrix(xform));
            var rotation = TransformSystem.GetWorldRotation(uid, XformQuery);
            _dockedBodies.Add(new DockedBody(uid, shuttle, body, center, rotation, 1f / body.InvI));
        }

        return true;
    }

    private void DriveDockedShuttles(float frameTime)
    {
        var move = Vector2.Zero;
        var turn = 0f;
        var brake = 0f;
        var moveCount = 0;
        var turnCount = 0;
        var brakeCount = 0;
        var mass = 0f;
        var center = Vector2.Zero;
        var velocity = Vector2.Zero;
        var speedLimit = float.MaxValue;
        var torqueCapacity = 0f;
        var activeHelm = false;
        var restricted = _dockedBodies.Exists(ship => ship.Shuttle.RestrictDockedPropulsion);

        foreach (var ship in _dockedBodies)
        {
            mass += ship.Body.Mass;
            center += ship.Center * ship.Body.Mass;
            velocity += ship.Body.LinearVelocity * ship.Body.Mass;
            speedLimit = MathF.Min(speedLimit, ship.Shuttle.BaseMaxLinearVelocity);
            if (!SharesDockedPropulsion(ship, restricted))
                continue;

            torqueCapacity += ship.Shuttle.AngularThrust;

            if (!_shuttlePilots.TryGetValue(ship.Uid, out var piloting))
                continue;

            activeHelm = true;
            foreach (var (_, pilot, _, console) in piloting.Item2)
            {
                var (strafe, rotation, brakes) = GetPilotVelocityInput(pilot);
                if (strafe != Vector2.Zero)
                {
                    move += (ship.Rotation + console.LocalRotation).RotateVec(strafe);
                    moveCount++;
                }

                if (rotation != 0f)
                {
                    turn -= rotation;
                    turnCount++;
                }

                if (brakes > 0f)
                {
                    brake += brakes;
                    brakeCount++;
                }
            }
        }

        center /= mass;
        velocity /= mass;
        move /= Math.Max(1, moveCount);
        turn /= Math.Max(1, turnCount);
        brake = brake / Math.Max(1, brakeCount) * ShuttleComponent.BrakeCoefficient;

        // The parallel axis term accounts for the bodies being spread out around the group center.
        var inertia = 0f;
        var angularMomentum = 0f;
        foreach (var ship in _dockedBodies)
        {
            var offset = ship.Center - center;
            inertia += ship.Inertia + ship.Body.Mass * offset.LengthSquared();
            var relativeVelocity = ship.Body.LinearVelocity - velocity;
            angularMomentum += ship.Inertia * ship.Body.AngularVelocity +
                ship.Body.Mass * (offset.X * relativeVelocity.Y - offset.Y * relativeVelocity.X);
        }

        var angularVelocity = angularMomentum / inertia;
        var braking = brake > 0f;
        var brakeDirection = -velocity;
        var speed = brakeDirection.Normalize();
        var request = braking ? brakeDirection * brake : move;
        var force = Vector2.Zero;
        var hasForwardThrust = false;
        foreach (var ship in _dockedBodies)
        {
            if (SharesDockedPropulsion(ship, restricted))
                force += GetDockedThrust(ship, request, ref hasForwardThrust);
            else
                _thruster.DisableLinearThrusters(ship.Shuttle);
        }

        var torque = torqueCapacity * turn;
        // A neutral helm holds zero yaw rate using the available gyros. It does not change the
        // formation's heading directly or undo rotation imposed by a collision in one tick.
        if (activeHelm && MathHelper.CloseTo(turn, 0f))
            torque = Math.Clamp(-angularVelocity * inertia / frameTime, -torqueCapacity, torqueCapacity);

        if (braking)
        {
            // Brake along the actual motion, even if the two hulls have asymmetric thruster layouts.
            force = brakeDirection * Math.Clamp(Vector2.Dot(force, brakeDirection), 0f, speed * mass / frameTime);
            torque = Math.Clamp(-angularVelocity * inertia / frameTime, -torqueCapacity * brake, torqueCapacity * brake);
        }
        else
        {
            if (!hasForwardThrust)
                speedLimit *= ShuttleComponent.ReverseSpeedMultiplier;

            var maxSpeed = MathF.Max(speedLimit, speed);
            var nextVelocity = velocity + force * (frameTime / mass);
            if (nextVelocity.LengthSquared() > maxSpeed * maxSpeed)
                force = (nextVelocity.Normalized() * maxSpeed - velocity) * (mass / frameTime);

            var maxTurnSpeed = MathF.Max(DockedMaxTurnSpeed, MathF.Abs(angularVelocity));
            torque = Math.Clamp(torque, (-maxTurnSpeed - angularVelocity) * inertia / frameTime,
                (maxTurnSpeed - angularVelocity) * inertia / frameTime);
        }

        var linearAcceleration = force / mass;
        var angularAcceleration = Math.Clamp(torque / inertia, -DockedMaxTurnAcceleration, DockedMaxTurnAcceleration);
        var turning = !MathHelper.CloseTo(torque, 0f);
        foreach (var ship in _dockedBodies)
        {
            _dockedPiloted.Add(ship.Uid);
            var offset = ship.Center - center;
            // Give each body the same rigid-body motion instead of pulling it along with the weld.
            var acceleration = linearAcceleration + angularAcceleration * new Vector2(-offset.Y, offset.X);
            var active = acceleration != Vector2.Zero || turning;
            PhysicsSystem.SetSleepingAllowed(ship.Uid, ship.Body, !active);
            if (acceleration != Vector2.Zero)
                PhysicsSystem.ApplyForce(ship.Uid, ship.Body.Mass * acceleration, body: ship.Body);
            if (turning)
                PhysicsSystem.ApplyTorque(ship.Uid, ship.Inertia * angularAcceleration, body: ship.Body);

            _thruster.SetAngularThrustVisualState(ship.Shuttle, turning && SharesDockedPropulsion(ship, restricted));
        }
    }

    private bool SharesDockedPropulsion(DockedBody ship, bool restricted)
        => !PreventPilotQuery.HasComp(ship.Uid) &&
            (!restricted || ship.Shuttle.RestrictDockedPropulsion || ship.Shuttle.AllowRestrictedDockedPropulsion);

    private Vector2 GetDockedThrust(DockedBody ship, Vector2 request, ref bool hasForwardThrust)
    {
        var local = (-ship.Rotation).RotateVec(request);
        var localForce = Vector2.Zero;
        for (var i = 0; i < DockedThrustDirections.Length; i++)
        {
            var direction = DockedThrustDirections[i];
            var throttle = Vector2.Dot(local, DockedThrustVectors[i]);
            if (throttle <= 0.001f || ship.Shuttle.LinearThrust[i] <= 0f)
            {
                _thruster.DisableLinearThrustDirection(ship.Shuttle, direction);
                continue;
            }

            localForce += DockedThrustVectors[i] * (ship.Shuttle.LinearThrust[i] * throttle);
            hasForwardThrust |= ship.Shuttle.ForwardThrusterCount[i] > 0;
            _thruster.EnableLinearThrustDirection(ship.Shuttle, direction);
        }

        return ship.Rotation.RotateVec(localForce);
    }
}
