// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Server.Radiation.Components;
using Content.Server.Radiation.Systems;
using Content.Shared.Radiation.Components;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Trauma;

public sealed class LeadShieldingTest : GameTest
{
    [TestCase("LeadShielding")]
    [TestCase("LeadShieldingCorner")]
    public async Task ShieldingStopsRadiationUntilItsWallIsRemoved(string prototype)
    {
        var map = await Pair.CreateTestMap();
        var wall = EntityUid.Invalid;
        var panel = EntityUid.Invalid;
        var receiver = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            var maps = SEntMan.System<SharedMapSystem>();
            maps.SetTile(map.Grid, new Vector2i(1, 0), map.Tile.Tile);
            maps.SetTile(map.Grid, new Vector2i(2, 0), map.Tile.Tile);

            var source = SEntMan.SpawnAtPosition(null, map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            var wallPosition = map.GridCoords.Offset(new Vector2(1.5f, 0.5f));
            wall = SEntMan.SpawnAtPosition("WallSolid", wallPosition);
            panel = SEntMan.SpawnAtPosition(prototype, wallPosition);
            receiver = SEntMan.SpawnAtPosition(null, map.GridCoords.Offset(new Vector2(2.5f, 0.5f)));
            var radiation = SEntMan.System<RadiationSystem>();
            radiation.SetIntensity((source, SEnsureComp<RadiationSourceComponent>(source)), 1000);
            radiation.SetCanReceive(receiver, true);
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.Zero);
            SEntMan.DeleteEntity(wall);
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SEntMan.EntityExists(panel), Is.False);
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.EqualTo(500).Within(0.001f));
        });
    }

    [Test]
    public async Task MatchingPanelsAndCornersHideTheMeetingCaps()
    {
        var map = await Pair.CreateTestMap();
        var corner = EntityUid.Invalid;
        var first = EntityUid.Invalid;
        var second = EntityUid.Invalid;
        var side = EntityUid.Invalid;
        await Server.WaitAssertion(() =>
        {
            corner = Mount("LeadShieldingCorner", 0, 0, Direction.South);
            first = Mount("LeadShielding", 1, 0, Direction.South);
            second = Mount("LeadShielding", 2, 0, Direction.South);
            Mount("LeadShielding", 3, 0, Direction.North);
            side = Mount("LeadShielding", 0, -1, Direction.East);
        });

        await Pair.RunTicksSync(2);
        await Server.WaitAssertion(() =>
        {
            AssertCaps(first, false, false);
            AssertCaps(second, false, true);
            AssertCaps(side, true, false);
            SEntMan.DeleteEntity(corner);
        });

        await Pair.RunTicksSync(2);
        await Server.WaitAssertion(() =>
        {
            AssertCaps(first, true, false);
            AssertCaps(side, true, true);
        });

        EntityUid Mount(string id, int x, int y, Direction facing)
        {
            SEntMan.System<SharedMapSystem>().SetTile(map.Grid, new Vector2i(x, y), map.Tile.Tile);
            var location = map.GridCoords.Offset(new Vector2(x + 0.5f, y + 0.5f));
            SEntMan.SpawnAtPosition("WallSolid", location);
            var panel = SEntMan.SpawnAtPosition(id, location);
            SEntMan.System<SharedTransformSystem>().SetLocalRotation(panel, facing.ToAngle());
            return panel;
        }

        void AssertCaps(EntityUid uid, bool left, bool right)
        {
            var appearance = SEntMan.System<SharedAppearanceSystem>();
            Assert.That(appearance.TryGetData<bool>(uid, LeadShieldingVisuals.LeftCap, out var leftVisible), Is.True);
            Assert.That(appearance.TryGetData<bool>(uid, LeadShieldingVisuals.RightCap, out var rightVisible), Is.True);
            Assert.That(leftVisible, Is.EqualTo(left));
            Assert.That(rightVisible, Is.EqualTo(right));
        }
    }
}

public sealed class LeadShieldingConstructionTest : InteractionTest
{
    [TestCase("LeadShielding", "LeadShieldingUnsecured")]
    [TestCase("LeadShieldingCorner", "LeadShieldingCornerUnsecured")]
    public async Task MountSecureAndRecoverLead(string prototype, string unsecured)
    {
        await Server.WaitAssertion(() =>
        {
            var target = MapData.GridCoords.Offset(new Vector2(-0.5f, 1.5f));
            SEntMan.System<SharedMapSystem>().SetTile(MapData.Grid, new Vector2i(-1, 1), MapData.Tile.Tile);
            TargetCoords = SEntMan.GetNetCoordinates(target);
        });

        await RunTicks(5);
        await StartConstruction(prototype, shouldSucceed: false);
        await Spawn("WallSolid");
        await StartConstruction(prototype);
        await InteractUsing("SheetLead1", 2);
        ClientAssertPrototype(unsecured, Target);
        await Interact(Screw);
        ClientAssertPrototype(prototype, Target);
        await Interact(Screw, Pry);
        AssertDeleted();
        await AssertEntityLookup(("SheetLead1", 2), ("WallSolid", 1));
    }
}
