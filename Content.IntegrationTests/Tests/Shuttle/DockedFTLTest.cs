using System.Numerics;
using Content.IntegrationTests.Fixtures;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;

namespace Content.IntegrationTests.Tests.Shuttle;

public sealed class DockedFTLTest : GameTest
{
    [TestCase(false, false)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public async Task DockedPairJumpsTogether(bool obstructArrival, bool carrier)
    {
        var server = Pair.Server;
        var origin = await Pair.CreateTestMap();
        var target = await Pair.CreateTestMap();
        var ents = server.ResolveDependency<IEntityManager>();
        var maps = ents.System<SharedMapSystem>();
        var transforms = ents.System<SharedTransformSystem>();
        var docking = ents.System<DockingSystem>();
        var shuttles = ents.System<ShuttleSystem>();
        var lead = EntityUid.Invalid;
        var passenger = EntityUid.Invalid;
        var leadDock = EntityUid.Invalid;
        var passengerDock = EntityUid.Invalid;
        var externalDock = EntityUid.Invalid;
        var berth = EntityUid.Invalid;
        var berthDock = EntityUid.Invalid;
        var console = EntityUid.Invalid;
        var oldArrivalTime = shuttles.DefaultArrivalTime;
        var oldMassLimit = shuttles.FTLMassLimit;
        var secondPassenger = EntityUid.Invalid;
        var middleDock = EntityUid.Invalid;
        var lastDock = EntityUid.Invalid;
        var arrivalPoint = new Vector2(100f, 100f);
        var arrivalAngle = Angle.FromDegrees(90);

        await server.WaitAssertion(() =>
        {
            ents.DeleteEntity(origin.Grid);
            ents.DeleteEntity(target.Grid);
            lead = CreateGrid(origin.MapId, Vector2.Zero);
            passenger = CreateGrid(origin.MapId, Vector2.UnitX);
            berth = CreateGrid(origin.MapId, -Vector2.UnitX);
            if (carrier)
            {
                ents.GetComponent<ShuttleComponent>(lead).DockedFTLCarrier = true;
                secondPassenger = CreateGrid(origin.MapId, 2f * Vector2.UnitX);
                ents.EnsureComponent<PreventFTLComponent>(secondPassenger);
                middleDock = SpawnDock(passenger, 90, 0.5f);
                lastDock = SpawnDock(secondPassenger, -90, 0.5f);
            }
            shuttles.Disable(berth);
            leadDock = SpawnDock(lead, 90);
            passengerDock = SpawnDock(passenger, -90);
            externalDock = SpawnDock(lead, -90, 0.5f);
            berthDock = SpawnDock(berth, 90, 0.5f);
            console = ents.SpawnAttachedTo("ComputerShuttle", new EntityCoordinates(lead, 0.5f, 2.5f));
            shuttles.TryAddFTLDestination(target.MapId, true, false, false, out _);
        });
        await server.WaitRunTicks(5);

        try
        {
            await server.WaitAssertion(() =>
            {
                docking.Dock((leadDock, Dock(leadDock)), (passengerDock, Dock(passengerDock)));
                docking.Dock((externalDock, Dock(externalDock)), (berthDock, Dock(berthDock)));
                var destination = new EntityCoordinates(target.MapUid, arrivalPoint);
                if (carrier)
                {
                    shuttles.FTLMassLimit = ents.GetComponent<PhysicsComponent>(lead).Mass * 1.1f;
                    docking.Dock((middleDock, Dock(middleDock)), (lastDock, Dock(lastDock)));
                    ents.EnsureComponent<FTLComponent>(passenger).State = FTLState.Cooldown;
                    ents.GetComponent<FTLComponent>(passenger).StateTime =
                        Content.Shared.Timing.StartEndTime.FromStartDuration(TimeSpan.Zero, TimeSpan.FromHours(1));
                }
                if (obstructArrival && !carrier)
                {
                    var obstacle = CreateGrid(target.MapId, arrivalPoint + Vector2.UnitY);
                    Assert.That(shuttles.TryGetDockedFTLGroup(lead, console, destination, arrivalAngle, target.MapId, out _), Is.False);
                    ents.DeleteEntity(obstacle);
                }

                Assert.That(shuttles.TryGetDockedFTLGroup(lead, console, destination, arrivalAngle, target.MapId, out var formation), Is.True);
                Assert.That(formation, Does.Contain(passenger));
                if (carrier)
                    Assert.That(formation, Does.Contain(secondPassenger));
                shuttles.DefaultArrivalTime = 0.25f;
                shuttles.FTLToCoordinates(lead, ents.GetComponent<ShuttleComponent>(lead), destination, arrivalAngle,
                    startupTime: 0.05f, hyperspaceTime: 2f, dockedFormation: formation);
                Assert.That(shuttles.CanFTL(passenger, out _), Is.False);
                Assert.That(docking.CanUndock((leadDock, Dock(leadDock))), Is.False);
                Assert.That(Dock(externalDock).Docked, Is.False);
            });
            await server.WaitRunTicks(30);

            await server.WaitAssertion(() =>
            {
                Assert.That(ents.GetComponent<FTLComponent>(lead).State, Is.EqualTo(FTLState.Travelling));
                var map = ents.GetComponent<TransformComponent>(lead).MapID;
                Assert.That(map, Is.Not.EqualTo(origin.MapId));
                Assert.That(map, Is.Not.EqualTo(target.MapId));
                AssertPair(map, Vector2.UnitX);
                if (obstructArrival)
                    CreateGrid(target.MapId, arrivalPoint + Vector2.UnitY);
            });
            await server.WaitRunTicks(150);

            await server.WaitAssertion(() =>
            {
                AssertPair(target.MapId, Vector2.UnitY);
                Assert.That(ents.GetComponent<TransformComponent>(berth).MapID, Is.EqualTo(origin.MapId));
                Assert.That(docking.CanUndock((leadDock, Dock(leadDock))), Is.True);
                var distance = Vector2.Distance(transforms.GetWorldPosition(lead), arrivalPoint);
                Assert.That(distance, obstructArrival ? Is.GreaterThan(1f) : Is.LessThan(0.1f));
            });
        }
        finally
        {
            await server.WaitPost(() =>
            {
                shuttles.DefaultArrivalTime = oldArrivalTime;
                shuttles.FTLMassLimit = oldMassLimit;
            });
        }

        DockingComponent Dock(EntityUid uid) => ents.GetComponent<DockingComponent>(uid);

        EntityUid SpawnDock(EntityUid grid, double angle, float y = 1.5f)
            => ents.SpawnAttachedTo("AirlockShuttle", new EntityCoordinates(grid, 0.5f, y), rotation: Angle.FromDegrees(angle));

        EntityUid CreateGrid(MapId map, Vector2 position)
        {
            var grid = maps.CreateGridEntity(map);
            transforms.SetLocalPosition(grid.Owner, position);
            for (var y = 0; y < 3; y++)
                maps.SetTile(grid.Owner, grid.Comp, new Vector2i(0, y), new Tile(1));

            ents.EnsureComponent<ShuttleComponent>(grid.Owner);
            return grid.Owner;
        }

        void AssertPair(MapId map, Vector2 offset)
        {
            Assert.That(ents.GetComponent<TransformComponent>(lead).MapID, Is.EqualTo(map));
            Assert.That(ents.GetComponent<TransformComponent>(passenger).MapID, Is.EqualTo(map));
            var distance = transforms.GetWorldPosition(passenger) - transforms.GetWorldPosition(lead);
            Assert.That(Vector2.Distance(distance, offset), Is.LessThan(0.15f));
            Assert.That(Dock(leadDock).DockedWith, Is.EqualTo(passengerDock));
            Assert.That(Dock(leadDock).DockJoint, Is.Not.Null);
            Assert.That(Dock(passengerDock).DockJoint, Is.SameAs(Dock(leadDock).DockJoint));
            var joint = Dock(leadDock).DockJoint;
            Assert.That(ents.GetComponent<JointComponent>(lead).GetJoints[joint.ID], Is.SameAs(joint));
            Assert.That(ents.GetComponent<JointComponent>(passenger).GetJoints[joint.ID], Is.SameAs(joint));
            var stabilizer = Dock(leadDock).StabilizerJoint;
            Assert.That(stabilizer, Is.Not.Null);
            Assert.That(ents.GetComponent<JointComponent>(lead).GetJoints[stabilizer.ID], Is.SameAs(stabilizer));
            Assert.That(ents.GetComponent<JointComponent>(passenger).GetJoints[stabilizer.ID], Is.SameAs(stabilizer));
            var leadBody = ents.GetComponent<PhysicsComponent>(lead);
            var passengerBody = ents.GetComponent<PhysicsComponent>(passenger);
            Assert.That(Vector2.Distance(leadBody.LinearVelocity, passengerBody.LinearVelocity), Is.LessThan(0.1f));
            if (carrier)
            {
                Assert.That(ents.GetComponent<TransformComponent>(secondPassenger).MapID, Is.EqualTo(map));
                var lastOffset = transforms.GetWorldPosition(secondPassenger) - transforms.GetWorldPosition(lead);
                Assert.That(Vector2.Distance(lastOffset, offset * 2f), Is.LessThan(0.15f));
                Assert.That(Dock(middleDock).DockedWith, Is.EqualTo(lastDock));
                Assert.That(ents.GetComponent<JointComponent>(secondPassenger).GetJoints, Does.ContainKey(Dock(lastDock).DockJointId));
            }
        }
    }
}
