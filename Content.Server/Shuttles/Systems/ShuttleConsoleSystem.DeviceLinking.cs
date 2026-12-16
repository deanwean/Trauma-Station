// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.DeviceLinking.Systems;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared.DeviceLinking;
using Content.Shared.Input;
using Content.Shared.Shuttles.BUIStates;
using Content.Shared.Shuttles.Components;
using Content.Trauma.Common.Shuttles.Events;
using Robust.Shared.Input.Binding;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleConsoleSystem
{
    [Dependency] private DeviceLinkSystem _deviceLink = default!;
    [Dependency] private IGameTiming _fighterFireTiming = default!;

    private void InitializeNf()
    {
        SubscribeLocalEvent<ShuttleConsoleComponent, ComponentStartup>(OnConsoleStartup);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ShuttleFire,
                InputCmdHandler.FromDelegate(OnFighterFirePressed, OnFighterFireReleased))
            .Register<ShuttleConsoleSystem>();

        Subs.BuiEvents<ShuttleConsoleComponent>(ShuttleConsoleUiKey.Key, subs =>
        {
            subs.Event<ShuttlePortButtonPressedMessage>(OnShuttlePortButtonPressed);
        });
    }

    private void OnShuttlePortButtonPressed(EntityUid uid, ShuttleConsoleComponent component, ShuttlePortButtonPressedMessage args)
    {
        if (!component.SourcePorts.Contains(args.SourcePort))
            return;

        if (args.SourcePort == FighterShuttleConsoleComponent.FirePort)
        {
            TryFireFighterConsole(uid, args.Actor);
            return;
        }

        _deviceLink.SendSignal(uid, args.SourcePort, true);
    }

    public override void Shutdown()
    {
        CommandBinds.Unregister<ShuttleConsoleSystem>();
        base.Shutdown();
    }

    private void OnFighterFirePressed(ICommonSession? session)
    {
        if (session?.AttachedEntity is { } pilot &&
            _pilotQuery.TryComp(pilot, out var pilotComponent) &&
            pilotComponent.Console is { } console)
        {
            pilotComponent.FighterFireHeld = TryFireFighterConsole(console, pilot);
        }
    }

    private void OnFighterFireReleased(ICommonSession? session)
    {
        if (session?.AttachedEntity is { } pilot && _pilotQuery.TryComp(pilot, out var component))
            component.FighterFireHeld = false;
    }

    private bool TryFireFighterConsole(EntityUid console, EntityUid pilot)
    {
        if (!TryComp<FighterShuttleConsoleComponent>(console, out var fighter) ||
            !_pilotQuery.TryComp(pilot, out var pilotComponent) ||
            pilotComponent.Console != console ||
            !_ui.IsUiOpen(console, ShuttleConsoleUiKey.Key, pilot) ||
            !Transform(console).Anchored ||
            !this.IsPowered(console, EntityManager) ||
            !_blocker.CanInteract(pilot, console))
            return false;

        var now = _fighterFireTiming.CurTime;
        if (now >= fighter.NextFirePulse)
        {
            fighter.NextFirePulse = now + FighterShuttleConsoleComponent.FirePulseInterval;
            _deviceLink.InvokePort(console, FighterShuttleConsoleComponent.FirePort);
        }

        return true;
    }

    private void OnConsoleStartup(EntityUid uid, ShuttleConsoleComponent component, ComponentStartup args)
    {
        // The implementation seems to be missing, but it's referenced in ShuttleConsoleSystem.cs
        // We'll handle updating the state and ensuring device link components
        DockingInterfaceState? dockState = null;
        UpdateState(uid, ref dockState);

        // Also ensure device link components are added for our port buttons
        EnsureDeviceLinkComponents(uid, component);
    }

    private void EnsureDeviceLinkComponents(EntityUid uid, ShuttleConsoleComponent component)
    {
        if (!TryComp<DeviceLinkSourceComponent>(uid, out var sourceComp))
            return;

        _deviceLink.EnsureSourcePorts(uid, component.SourcePorts.ToArray());

        // Clear all signal states to prevent unwanted signals when establishing new connections
        foreach (var sourcePort in component.SourcePorts)
            _deviceLink.ClearSignal((uid, sourceComp), sourcePort);
    }
}
