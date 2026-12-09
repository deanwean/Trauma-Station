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
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests.Shuttle;

public sealed class DockedFlightTest : GameTest
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task EitherHelmUsesDockedPropulsion(bool propulsionOnSecondShip, bool restrictPropulsion)
    {
        var server = Pair.Server;
        var map = await Pair.CreateTestMap();
        var ents = server.ResolveDependency<IEntityManager>();
        var maps = ents.System<SharedMapSystem>();
        var transforms = ents.System<SharedTransformSystem>();
        var docking = ents.System<DockingSystem>();
        var physics = ents.System<SharedPhysicsSystem>();
        var a = EntityUid.Invalid;
        var b = EntityUid.Invalid;
        var dockA = EntityUid.Invalid;
        var dockB = EntityUid.Invalid;
        PilotComponent pilotA = null;
        PilotComponent pilotB = null;

        await server.WaitAssertion(() =>
        {
            ents.DeleteEntity(map.Grid);
            (a, dockA, pilotA) = CreateShip(Vector2.Zero, Angle.FromDegrees(90));
            (b, dockB, pilotB) = CreateShip(Vector2.UnitX, Angle.FromDegrees(-90));
        });
        await server.WaitRunTicks(5);

        var poweredGrid = propulsionOnSecondShip ? b : a;
        var helmWithPropulsion = propulsionOnSecondShip ? pilotB : pilotA;
        var helmWithoutPropulsion = propulsionOnSecondShip ? pilotA : pilotB;
        await server.WaitAssertion(() =>
        {
            // Only one ship has north/south thrusters and a gyro.
            var thrust = ents.GetComponent<ShuttleComponent>(poweredGrid);
            thrust.LinearThrust[0] = thrust.LinearThrust[2] = 80000f;
            thrust.ForwardThrusterCount[0] = thrust.ForwardThrusterCount[2] = 1;
            thrust.AngularThrust = 50000f;
            docking.Dock((dockA, ents.GetComponent<DockingComponent>(dockA)),
                (dockB, ents.GetComponent<DockingComponent>(dockB)));
            thrust.RestrictDockedPropulsion = restrictPropulsion;
            helmWithPropulsion.HeldButtons = restrictPropulsion ? ShuttleButtons.None : ShuttleButtons.StrafeDown;
            helmWithoutPropulsion.HeldButtons = ShuttleButtons.StrafeUp;
        });
        await server.WaitRunTicks(5);

        if (restrictPropulsion)
        {
            await server.WaitAssertion(() =>
            {
                Assert.That(Body(a).LinearVelocity.Y, Is.EqualTo(0f).Within(0.05f));
                Assert.That(Body(b).LinearVelocity.Y, Is.EqualTo(0f).Within(0.05f));
                ents.GetComponent<ShuttleComponent>(b).AllowRestrictedDockedPropulsion = true;
                helmWithPropulsion.HeldButtons = ShuttleButtons.StrafeDown;
            });
            await server.WaitRunTicks(5);
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(Body(a).LinearVelocity.Y, Is.EqualTo(0f).Within(0.05f));
            Assert.That(Body(b).LinearVelocity.Y, Is.EqualTo(0f).Within(0.05f));
            helmWithPropulsion.HeldButtons = ShuttleButtons.None;
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(Body(a).LinearVelocity.Y, Is.GreaterThan(0.1f));
            Assert.That(Body(b).LinearVelocity.Y, Is.EqualTo(Body(a).LinearVelocity.Y).Within(0.1f));
            helmWithoutPropulsion.HeldButtons = ShuttleButtons.Brake;
        });
        await server.WaitRunTicks(8);

        await server.WaitAssertion(() =>
        {
            Assert.That(Body(a).LinearVelocity.Y, Is.EqualTo(0f).Within(0.1f));
            Assert.That(Body(b).LinearVelocity.Y, Is.EqualTo(0f).Within(0.1f));
            helmWithoutPropulsion.HeldButtons = ShuttleButtons.RotateLeft;
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(MathF.Abs(Body(a).AngularVelocity), Is.GreaterThan(0.05f));
            Assert.That(Body(b).AngularVelocity, Is.EqualTo(Body(a).AngularVelocity).Within(0.1f));
            docking.Undock((dockA, ents.GetComponent<DockingComponent>(dockA)));
            helmWithoutPropulsion.HeldButtons = ShuttleButtons.StrafeUp;
            foreach (var grid in new[] { a, b })
            {
                physics.SetLinearVelocity(grid, Vector2.Zero);
                physics.SetAngularVelocity(grid, 0f);
            }
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            Assert.That(Body(a).LinearVelocity.Length(), Is.LessThan(0.1f));
            Assert.That(Body(b).LinearVelocity.Length(), Is.LessThan(0.1f));
        });

        PhysicsComponent Body(EntityUid grid) => ents.GetComponent<PhysicsComponent>(grid);

        (EntityUid Grid, EntityUid Dock, PilotComponent Pilot) CreateShip(Vector2 offset, Angle dockAngle)
        {
            var grid = maps.CreateGridEntity(map.MapId);
            transforms.SetLocalPosition(grid.Owner, offset);
            for (var y = 0; y < 3; y++)
                maps.SetTile(grid.Owner, grid.Comp, new Vector2i(0, y), new Tile(1));

            ents.EnsureComponent<ShuttleComponent>(grid.Owner);
            var dock = ents.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(grid.Owner, 0.5f, 1.5f), rotation: dockAngle);
            var coords = new EntityCoordinates(grid.Owner, 0.5f, 0.5f);
            var console = ents.SpawnAttachedTo("ComputerShuttle", coords);
            var controller = ents.SpawnAttachedTo(null, coords);
            ents.AddComponent<InputMoverComponent>(controller);
            var pilot = ents.AddComponent<PilotComponent>(controller);
            pilot.Console = console;
            pilot.Position = coords;
            return (grid.Owner, dock, pilot);
        }
    }
}
