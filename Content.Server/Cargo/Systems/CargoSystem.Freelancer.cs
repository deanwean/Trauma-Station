// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Construction;
using Content.Shared.Cargo.Components;
using Content.Shared.Interaction;
using Content.Shared.Stacks;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;

namespace Content.Server.Cargo.Systems;

public sealed partial class CargoSystem
{
    private static readonly ProtoId<StackPrototype> FreelancerCashType = "Credit";

    private void InitializeFreelancerConsole()
    {
        SubscribeLocalEvent<CargoOrderConsoleComponent, ConstructionChangeEntityEvent>(OnFreelancerConsoleChanged);
        SubscribeLocalEvent<CargoOrderConsoleComponent, EntityTerminatingEvent>(OnFreelancerConsoleTerminating);
        SubscribeLocalEvent<FreelancerFrameCashComponent, EntRemovedFromContainerMessage>(OnFreelancerBoardRemoved);
        SubscribeLocalEvent<FreelancerFrameCashComponent, EntityTerminatingEvent>(OnFreelancerFrameTerminating);
    }

    private bool IsFreelancerConsole(EntityUid uid)
        => TryComp<StationBankAccountComponent>(uid, out var bank) && bank.Independent;

    private EntityUid? GetOrderOwner(EntityUid console)
        => IsFreelancerConsole(console) ? console : _station.GetOwningStation(console);

    private void DepositFreelancerCash(EntityUid uid, CargoOrderConsoleComponent console, ref InteractUsingEvent args)
    {
        if (!TryComp<StationBankAccountComponent>(uid, out var bank) ||
            !HasComp<CashComponent>(args.Used) ||
            !TryComp<StackComponent>(args.Used, out var cash) ||
            cash.StackTypeId != FreelancerCashType || cash.Unlimited || cash.Count <= 0)
            return;

        var balance = GetBalanceFromAccount((uid, bank), console.Account);
        if (cash.Count > int.MaxValue - balance || !TryQueueDel(args.Used))
            return;

        UpdateBankAccount((uid, bank), cash.Count, console.Account);
        _audio.PlayPvs(ApproveSound, uid);
        args.Handled = true;
    }

    private void OnFreelancerConsoleChanged(EntityUid uid, CargoOrderConsoleComponent console, ConstructionChangeEntityEvent args)
    {
        // A partly dismantled frame still contains the board. Hold the cash there until it is taken out.
        if (uid != args.Old || MetaData(args.New).EntityPrototype?.ID != "ComputerFrame")
            return;

        var cash = DrainFreelancerBalance(uid, console);
        if (cash > 0)
            EnsureComp<FreelancerFrameCashComponent>(args.New).Cash = cash;
    }

    private void OnFreelancerConsoleTerminating(Entity<CargoOrderConsoleComponent> ent, ref EntityTerminatingEvent args)
    {
        DropFreelancerCash(ent, DrainFreelancerBalance(ent, ent.Comp));
    }

    private int DrainFreelancerBalance(EntityUid uid, CargoOrderConsoleComponent console)
    {
        if (!TryComp<StationBankAccountComponent>(uid, out var bank) || !bank.Independent)
            return 0;

        var cash = GetBalanceFromAccount((uid, bank), console.Account);
        if (cash > 0)
            UpdateBankAccount((uid, bank), -cash, console.Account);

        return cash;
    }

    private void OnFreelancerBoardRemoved(EntityUid uid, FreelancerFrameCashComponent frame, EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID == "board")
            DropFreelancerFrameCash(uid, frame);
    }

    private void OnFreelancerFrameTerminating(Entity<FreelancerFrameCashComponent> ent, ref EntityTerminatingEvent args)
    {
        DropFreelancerFrameCash(ent, ent.Comp);
    }

    private void DropFreelancerFrameCash(EntityUid uid, FreelancerFrameCashComponent frame)
    {
        var cash = frame.Cash;
        frame.Cash = 0;
        DropFreelancerCash(uid, cash);
    }

    private void DropFreelancerCash(EntityUid uid, int cash)
    {
        if (cash <= 0)
            return;

        var xform = Transform(uid);
        if (xform.MapUid == null || TerminatingOrDeleted(xform.ParentUid) || TerminatingOrDeleted(xform.MapUid))
            return;

        _stack.SpawnMultipleAtPosition(FreelancerCashType, cash, xform.Coordinates);
    }
}

/// <summary>
/// Holds the remaining cash while a freelancer console is in the process of being disassembled.
/// </summary>
[RegisterComponent]
public sealed partial class FreelancerFrameCashComponent : Component
{
    [DataField]
    public int Cash;
}
