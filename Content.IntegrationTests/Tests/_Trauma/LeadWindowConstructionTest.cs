// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.IntegrationTests.Tests.Interaction;
using Content.Shared.Cargo.Prototypes;
using Content.Shared.RCD.Components;
using Content.Shared.Stacks;
using Robust.Shared.Containers;

namespace Content.IntegrationTests.Tests._Trauma;

public sealed class LeadWindowConstructionTest : InteractionTest
{
    private const string LeadSheet = "SheetLead1";
    private const string LeadGlass = "SheetLeadGlass1";
    private const string ReinforcedLeadGlass = "SheetReinforcedLeadGlass1";
    private const string Plasteel = "SheetPlasteel1";
    private static readonly ProtoId<CargoProductPrototype> LeadOrder = "MaterialLead";

    [TestCase("LeadWindow", LeadGlass, 2, false)]
    [TestCase("LeadWindowDirectional", LeadGlass, 1, false)]
    [TestCase("ReinforcedLeadWindow", ReinforcedLeadGlass, 2, true)]
    [TestCase("ReinforcedLeadWindowDirectional", ReinforcedLeadGlass, 1, false)]
    public async Task InstallAndDisassembleLeadWindow(string window, string sheet, int count, bool welded)
    {
        await StartConstruction(window);
        await InteractUsing(sheet, count);
        ClientAssertPrototype(window, Target);

        await Server.WaitAssertion(() =>
        {
            Assert.That(SComp<RCDDeconstructableComponent>(STarget!.Value).Deconstructable, Is.False);
        });

        if (welded)
            await Interact(Weld, Screw, Pry, Weld, Screw, Wrench);
        else
            await Interact(Screw, Pry, Screw, Wrench);

        AssertDeleted();
        await AssertEntityLookup((sheet, count));
    }

    [Test]
    public async Task CraftAndReinforceLeadGlass()
    {
        await PlaceInHands(Glass);
        await Spawn(LeadSheet);
        await CraftItem("SheetLeadGlass");
        var leadGlass = await FindEntity(LeadGlass);
        Assert.That(SComp<StackComponent>(leadGlass).Count, Is.EqualTo(1));

        await Spawn(Plasteel);
        await CraftItem("SheetReinforcedLeadGlass");
        var reinforced = await FindEntity(ReinforcedLeadGlass);
        Assert.That(SComp<StackComponent>(reinforced).Count, Is.EqualTo(1));
    }

    [Test]
    public async Task CraftReinforcedLeadGlassFromRawSheets()
    {
        await PlaceInHands(Glass);
        await Spawn(LeadSheet);
        await Spawn(Plasteel);
        await CraftItem("SheetReinforcedLeadGlassDirect");
        var reinforced = await FindEntity(ReinforcedLeadGlass);
        Assert.That(SComp<StackComponent>(reinforced).Count, Is.EqualTo(1));
    }

    [Test]
    public async Task CargoOrderContainsTenLeadSheets()
    {
        var order = SProtoMan.Index(LeadOrder);
        Assert.That(order.Cost, Is.EqualTo(1500));
        await SpawnTarget(order.Product);

        await Server.WaitAssertion(() =>
        {
            var container = SEntMan.System<SharedContainerSystem>().GetContainer(STarget!.Value, "entity_storage");
            Assert.That(container.ContainedEntities, Has.Count.EqualTo(1));
            Assert.That(SComp<StackComponent>(container.ContainedEntities[0]).Count, Is.EqualTo(10));
        });
    }
}
