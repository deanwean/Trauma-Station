using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests.Shuttle;

public sealed class MobileDockStabilityTest : GameTest
{
    [Test]
    public async Task AsymmetricShipsStayAlignedThroughAFullTurn()
    {
        var server = Pair.Server;
        var map = await Pair.CreateTestMap();
        var ents = server.ResolveDependency<IEntityManager>();
        var maps = ents.System<SharedMapSystem>();
        var xforms = ents.System<SharedTransformSystem>();
        var docking = ents.System<DockingSystem>();
        var physics = ents.System<SharedPhysicsSystem>();
        var lead = EntityUid.Invalid;
        var passenger = EntityUid.Invalid;
        var dockA = EntityUid.Invalid;
        var dockB = EntityUid.Invalid;
        PilotComponent pilot = null;

        await server.WaitAssertion(() =>
        {
            ents.DeleteEntity(map.Grid);
            lead = CreateShip(10, 6, Vector2.Zero, Angle.Zero);
            passenger = CreateShip(5, 3, new Vector2(2.1f, 4.05f), Angle.FromDegrees(176));
            dockA = SpawnDock(lead, 2.5f);
            dockB = SpawnDock(passenger, 1.5f);
            var coords = new EntityCoordinates(lead, 0.5f, 0.5f);
            var controller = ents.SpawnAttachedTo(null, coords);
            ents.AddComponent<InputMoverComponent>(controller);
            pilot = ents.AddComponent<PilotComponent>(controller);
            pilot.Console = ents.SpawnAttachedTo("ComputerShuttle", coords);
            pilot.Position = coords;
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(docking.CanDock((dockA, Dock(dockA)), (dockB, Dock(dockB))), Is.True);
            docking.Dock((dockA, Dock(dockA)), (dockB, Dock(dockB)));
            Assert.That(Dock(dockA).DockJoint!.CollideConnected, Is.False);
            Assert.That(Dock(dockA).StabilizerJoint, Is.Not.Null);
            var thrust = ents.GetComponent<ShuttleComponent>(lead);
            thrust.AngularThrust = 1_500_000f;
            thrust.LinearThrust[2] = 800_000f;
            thrust.ForwardThrusterCount[2] = 1;
        });
        await server.WaitRunTicks(15);

        var accumulatedAngle = 0d;
        var previousHeading = Angle.Zero;
        await server.WaitAssertion(() =>
        {
            AssertAligned();
            previousHeading = xforms.GetWorldRotation(lead);
            pilot.HeldButtons = ShuttleButtons.RotateLeft;
        });

        for (var i = 0; i < 27; i++)
        {
            await server.WaitRunTicks(9);
            await server.WaitAssertion(() =>
            {
                AssertAligned();
                var heading = xforms.GetWorldRotation(lead);
                var delta = Angle.ShortestDistance(previousHeading, heading).Theta;
                Assert.That(Math.Abs(delta), Is.LessThan(0.55d));
                accumulatedAngle += delta;
                previousHeading = heading;
            });
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(Math.Abs(accumulatedAngle), Is.GreaterThan(Math.Tau));
            pilot.HeldButtons = ShuttleButtons.None;
        });
        await server.WaitRunTicks(40);

        var straightHeading = Angle.Zero;
        await server.WaitAssertion(() =>
        {
            Assert.That(MathF.Abs(Body(lead).AngularVelocity), Is.LessThan(0.025f));
            Assert.That(MathF.Abs(Body(passenger).AngularVelocity), Is.LessThan(0.025f));
            straightHeading = xforms.GetWorldRotation(lead);
            pilot.HeldButtons = ShuttleButtons.StrafeUp;
        });
        await server.WaitRunTicks(90);

        await server.WaitAssertion(() =>
        {
            AssertAligned();
            var heading = xforms.GetWorldRotation(lead);
            Assert.That(Math.Abs(Angle.ShortestDistance(straightHeading, heading).Theta), Is.LessThan(0.04));
            var localSpeed = (-straightHeading).RotateVec(Body(lead).LinearVelocity);
            Assert.That(localSpeed.Y, Is.GreaterThan(1f));
            Assert.That(MathF.Abs(localSpeed.X), Is.LessThan(0.6f));
            docking.Undock((dockA, Dock(dockA)));
            Assert.That(ents.GetComponent<JointComponent>(lead).JointCount, Is.Zero);
            Assert.That(ents.GetComponent<JointComponent>(passenger).JointCount, Is.Zero);
        });

        DockingComponent Dock(EntityUid uid) => ents.GetComponent<DockingComponent>(uid);
        PhysicsComponent Body(EntityUid uid) => ents.GetComponent<PhysicsComponent>(uid);

        EntityUid CreateShip(int width, int height, Vector2 position, Angle angle)
        {
            var grid = maps.CreateGridEntity(map.MapId);
            for (var x = 1 - width; x <= 0; x++)
            for (var y = 0; y < height; y++)
                maps.SetTile(grid.Owner, grid.Comp, new Vector2i(x, y), new Tile(1));

            xforms.SetLocalPosition(grid.Owner, position);
            xforms.SetLocalRotation(grid.Owner, angle);
            return grid.Owner;
        }

        EntityUid SpawnDock(EntityUid uid, float y)
            => ents.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(uid, 0.5f, y), rotation: Angle.FromDegrees(90));

        void AssertAligned()
        {
            var (posA, dirA) = xforms.GetWorldPositionRotation(dockA);
            var (posB, dirB) = xforms.GetWorldPositionRotation(dockB);
            var gap = (posA + dirA.ToWorldVec() / 2f) - (posB + dirB.ToWorldVec() / 2f);
            Assert.That(gap.Length(), Is.LessThan(0.08f));
            Assert.That(Math.Abs(Angle.ShortestDistance(dirA.Opposite(), dirB).Theta), Is.LessThan(0.035));
            Assert.That(Dock(dockA).DockedWith, Is.EqualTo(dockB));
        }
    }
}
