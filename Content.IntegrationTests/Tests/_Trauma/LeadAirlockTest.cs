// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Destructible;
using Content.Server.Doors.Systems;
using Content.Server.Radiation.Components;
using Content.Server.Radiation.Systems;
using Content.Shared.Doors.Components;
using Content.Shared.Radiation.Components;
using Content.Shared.RCD.Components;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Trauma;

public sealed class LeadAirlockTest : GameTest
{
    private static readonly EntProtoId LeadAirlock = "AirlockLead";

    [Test]
    public async Task ShieldingFollowsDoorState()
    {
        var map = await Pair.CreateTestMap();
        var airlock = EntityUid.Invalid;
        var receiver = EntityUid.Invalid;
        var doors = SEntMan.System<DoorSystem>();

        await Server.WaitAssertion(() =>
        {
            var maps = SEntMan.System<SharedMapSystem>();
            maps.SetTile(map.Grid, new Vector2i(1, 0), map.Tile.Tile);
            maps.SetTile(map.Grid, new Vector2i(2, 0), map.Tile.Tile);

            var source = SEntMan.SpawnAtPosition(null, map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            airlock = SSpawn(LeadAirlock, map.GridCoords.Offset(new Vector2(1.5f, 0.5f)));
            receiver = SEntMan.SpawnAtPosition(null, map.GridCoords.Offset(new Vector2(2.5f, 0.5f)));

            var radiation = SEntMan.System<RadiationSystem>();
            radiation.SetIntensity((source, SEnsureComp<RadiationSourceComponent>(source)), 200);
            radiation.SetCanReceive(receiver, true);

            // AirlockExternal inherits the 200-damage destruction threshold from StructureHealthDoor.
            Assert.That(SEntMan.System<DestructibleSystem>().DestroyedAt(airlock).Float(), Is.EqualTo(250f));
            Assert.That(SComp<RCDDeconstructableComponent>(airlock).Deconstructable, Is.False);
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<DoorComponent>(airlock).State, Is.EqualTo(DoorState.Closed));
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.Zero);
            doors.StartOpening(airlock);
        });

        await RunSeconds(2.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<DoorComponent>(airlock).State, Is.EqualTo(DoorState.Open));
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.EqualTo(100).Within(0.001f));
            doors.StartClosing(airlock);
        });

        await RunSeconds(2.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<DoorComponent>(airlock).State, Is.EqualTo(DoorState.Closed));
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.Zero);
        });
    }
}
