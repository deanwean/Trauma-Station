// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Destructible;
using Content.Server.Radiation.Components;
using Content.Server.Radiation.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Damage.Systems;
using Content.Shared.Radiation.Components;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._Trauma;

public sealed class LeadWindowTest : GameTest
{
    private static readonly ProtoId<DamageTypePrototype> Structural = "Structural";

    [TestCase("LeadWindow", "ReinforcedLeadWindow", 2f, 100, 350)]
    [TestCase("LeadWindowDirectional", "ReinforcedLeadWindowDirectional", 4f, 50, 175)]
    public async Task ShieldingStopsAtTheBreakThreshold(string leadWindow, string reinforcedLeadWindow,
        float attenuatedRadiation, int leadDamage, int reinforcedDamage)
    {
        var map = await Pair.CreateTestMap();
        var receiver = EntityUid.Invalid;
        var reinforced = EntityUid.Invalid;
        var secondReinforced = EntityUid.Invalid;
        var paneCoordinates = map.GridCoords.Offset(new Vector2(1.5f, 0.5f));

        await Server.WaitAssertion(() =>
        {
            var maps = SEntMan.System<SharedMapSystem>();
            maps.SetTile(map.Grid, new Vector2i(1, 0), map.Tile.Tile);
            maps.SetTile(map.Grid, new Vector2i(2, 0), map.Tile.Tile);

            var source = SEntMan.SpawnAtPosition(null, map.GridCoords.Offset(new Vector2(0.5f, 0.5f)));
            receiver = SEntMan.SpawnAtPosition(null, map.GridCoords.Offset(new Vector2(2.5f, 0.5f)));
            var radiation = SEntMan.System<RadiationSystem>();
            radiation.SetIntensity((source, SEnsureComp<RadiationSourceComponent>(source)), 200);
            radiation.SetCanReceive(receiver, true);

            var ordinary = SSpawn(leadWindow, paneCoordinates);
            Assert.That(SEntMan.System<DestructibleSystem>().DestroyedAt(ordinary).Float(), Is.EqualTo(leadDamage));
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation,
                Is.EqualTo(attenuatedRadiation).Within(0.001f));
            reinforced = SSpawn(reinforcedLeadWindow, paneCoordinates);
            secondReinforced = SSpawn(reinforcedLeadWindow, paneCoordinates);
            Assert.That(SEntMan.System<DestructibleSystem>().DestroyedAt(reinforced).Float(), Is.EqualTo(reinforcedDamage));
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.Zero);
            SRemComp<RadiationBlockerComponent>(reinforced);
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation, Is.Zero);
            var structural = SProtoMan.Index(Structural);
            var damage = new DamageSpecifier(structural, reinforcedDamage);
            SEntMan.System<DamageableSystem>().TryChangeDamage(secondReinforced, damage, ignoreResistances: true);
        });

        await RunSeconds(1.2f);
        await Server.WaitAssertion(() =>
        {
            Assert.That(SDeleted(secondReinforced), Is.True);
            Assert.That(SComp<RadiationReceiverComponent>(receiver).CurrentRadiation,
                Is.EqualTo(attenuatedRadiation).Within(0.001f));
        });
    }
}
