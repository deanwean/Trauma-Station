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

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleConsoleSystem
{
    [Dependency] private DeviceLinkSystem _deviceLink = default!;

    private void InitializeNf()
    {
        SubscribeLocalEvent<ShuttleConsoleComponent, ComponentStartup>(OnConsoleStartup);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ShuttleFire, InputCmdHandler.FromDelegate(OnFighterFirePressed))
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
            TryFireFighterConsole(console, pilot);
        }
    }

    private void TryFireFighterConsole(EntityUid console, EntityUid pilot)
    {
        if (!HasComp<FighterShuttleConsoleComponent>(console) ||
            !_pilotQuery.TryComp(pilot, out var pilotComponent) ||
            pilotComponent.Console != console ||
            !Transform(console).Anchored ||
            !this.IsPowered(console, EntityManager) ||
            !_blocker.CanInteract(pilot, console))
            return;

        _deviceLink.InvokePort(console, FighterShuttleConsoleComponent.FirePort);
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
