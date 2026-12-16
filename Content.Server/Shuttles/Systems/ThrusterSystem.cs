using System.Numerics;
using Content.Server.Audio;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Server.Shuttles.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Examine;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Physics;
using Content.Shared.Shuttles.Components;
using Content.Shared.Temperature;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using Content.Shared.Localizations;
using Content.Shared.Power;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ThrusterSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private AmbientSoundSystem _ambient = default!;
    [Dependency] private FixtureSystem _fixtureSystem = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private SharedPointLightSystem _light = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private TurfSystem _turf = default!;

    [Dependency] private EntityQuery<ThrusterComponent> _thrusterQuery = default!;
    [Dependency] private EntityQuery<AppearanceComponent> _appearanceQuery = default!;

    // Essentially whenever thruster enables we update the shuttle's available impulses which are used for movement.
    // This is done for each direction available.

    public const string BurnFixture = "thruster-burn";

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ThrusterComponent, ActivateInWorldEvent>(OnActivateThruster);
        SubscribeLocalEvent<ThrusterComponent, ComponentInit>(OnThrusterInit);
        SubscribeLocalEvent<ThrusterComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<ThrusterComponent, ComponentShutdown>(OnThrusterShutdown);
        SubscribeLocalEvent<ThrusterComponent, PowerChangedEvent>(OnPowerChange);
        SubscribeLocalEvent<ThrusterComponent, AnchorStateChangedEvent>(OnAnchorChange);
        SubscribeLocalEvent<ThrusterComponent, MoveEvent>(OnRotate);
        SubscribeLocalEvent<ThrusterComponent, IsHotEvent>(OnIsHotEvent);
        SubscribeLocalEvent<ThrusterComponent, StartCollideEvent>(OnStartCollide);
        SubscribeLocalEvent<ThrusterComponent, EndCollideEvent>(OnEndCollide);

        SubscribeLocalEvent<ThrusterComponent, ExaminedEvent>(OnThrusterExamine);

        SubscribeLocalEvent<ShuttleComponent, TileChangedEvent>(OnShuttleTileChange);
        SubscribeLocalEvent<ShuttleComponent, MassDataChangedEvent>(OnShuttleMassChange);
    }

    private void OnThrusterExamine(EntityUid uid, ThrusterComponent component, ExaminedEvent args)
    {
        // Powered is already handled by other power components
        var enabled = Loc.GetString(component.Enabled ? "thruster-comp-enabled" : "thruster-comp-disabled");

        using (args.PushGroup(nameof(ThrusterComponent)))
        {
            args.PushMarkup(enabled);

            if (component.Type == ThrusterType.Linear &&
                TryComp(uid, out TransformComponent? xform) &&
                xform.Anchored)
            {
                var nozzleLocalization = ContentLocalizationManager.FormatDirection(xform.LocalRotation.Opposite().ToWorldVec().GetDir()).ToLower();
                var nozzleDir = Loc.GetString("thruster-comp-nozzle-direction",
                    ("direction", nozzleLocalization));

                args.PushMarkup(nozzleDir);

                var exposed = NozzleExposed(xform);

                var nozzleText =
                    Loc.GetString(exposed ? "thruster-comp-nozzle-exposed" : "thruster-comp-nozzle-not-exposed");

                args.PushMarkup(nozzleText);
            }
        }
    }

    private void OnIsHotEvent(EntityUid uid, ThrusterComponent component, IsHotEvent args)
    {
        args.IsHot = component.Type != ThrusterType.Angular && component.IsOn;
    }

    private void OnShuttleTileChange(EntityUid uid, ShuttleComponent component, ref TileChangedEvent args)
    {
        foreach (var change in args.Changes)
        {
            // BUG: TileChangedEvent is called prior to updating the PhysicsComponent, so we are always one-update behind.

            // If the old tile was space but the new one isn't then disable all adjacent thrusters
            if (_turf.IsSpace(change.NewTile) || !_turf.IsSpace(change.OldTile))
                continue;

            var tilePos = change.GridIndices;
            var grid = Comp<MapGridComponent>(uid);

            for (var x = -1; x <= 1; x++)
            {
                for (var y = -1; y <= 1; y++)
                {
                    if (x != 0 && y != 0)
                        continue;

                    var checkPos = tilePos + new Vector2i(x, y);
                    var enumerator = _mapSystem.GetAnchoredEntities(uid, grid, checkPos);

                    while (enumerator.MoveNext(out var ent))
                    {
                        if (!_thrusterQuery.TryGetComponent(ent.Value, out var thruster) || !thruster.RequireSpace)
                            continue;

                        // Work out if the thruster is facing this direction
                        var xform = Transform(ent.Value);
                        var direction = xform.LocalRotation.ToWorldVec();

                        if (new Vector2i((int)direction.X, (int)direction.Y) != new Vector2i(x, y))
                            continue;

                        DisableThruster(ent.Value, thruster, xform.GridUid);
                    }
                }
            }
        }
    }

    private void OnShuttleMassChange(Entity<ShuttleComponent> ent, ref MassDataChangedEvent args)
    {
        // The shuttle's inertia has changed, so subtraction would be incorrect. We have to re-accumulate.
        ent.Comp.AngularThrust = 0f;

        foreach (var thrusterUid in ent.Comp.AngularThrusters)
        {
            if (!TryComp<ThrusterComponent>(thrusterUid, out var thrusterComp))
                continue;

            ent.Comp.AngularThrust += thrusterComp.Thrust * GetInertiaThresholdScale((thrusterUid, thrusterComp));

            if (!TryComp<ApcPowerReceiverComponent>(thrusterUid, out var thrusterPowerReceiver))
                continue;

            UpdatePowerLoad((thrusterUid, thrusterComp), thrusterPowerReceiver);
        }
    }

    private void OnActivateThruster(EntityUid uid, ThrusterComponent component, ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex || !component.ToggleOnInteract)
            return;

        component.Enabled ^= true;

        if (!component.Enabled)
        {
            DisableThruster(uid, component);
            args.Handled = true;
        }
        else if (CanEnable(uid, component))
        {
            EnableThruster(uid, component);
            args.Handled = true;
        }
    }

    private void UpdatePowerLoad(Entity<ThrusterComponent> ent, ApcPowerReceiverComponent? apcPowerReceiver = null)
    {
        if (!Resolve(ent, ref apcPowerReceiver, false)) // Trauma - dont log for unpowered thrusters
            return;

        apcPowerReceiver.Load = ent.Comp.BasePowerLoad * GetInertiaThresholdScale(ent);
    }

    /// <summary>
    /// If the thruster rotates change the direction where the linear thrust is applied
    /// </summary>
    private void OnRotate(EntityUid uid, ThrusterComponent component, ref MoveEvent args)
    {
        // TODO: Disable visualizer for old direction
        // TODO: Don't make them rotatable and make it require anchoring.

        if (!component.Enabled ||
            !TryComp(uid, out TransformComponent? xform) ||
            !TryComp(xform.GridUid, out ShuttleComponent? shuttleComponent))
        {
            return;
        }

        var canEnable = CanEnable(uid, component);

        // If it's not on then don't enable it inadvertantly (given we don't have an old rotation)
        if (!canEnable && !component.IsOn)
            return;

        // Enable it if it was turned off but new tile is valid
        if (!component.IsOn && canEnable)
        {
            EnableThruster(uid, component);
            return;
        }

        // Disable if new tile invalid
        if (component.IsOn && !canEnable)
        {
            DisableThruster(uid, component, args.OldPosition.EntityId, xform, args.OldRotation);
            return;
        }

        var oldDirection = (int)args.OldRotation.GetCardinalDir() / 2;
        var direction = (int)args.NewRotation.GetCardinalDir() / 2;
        var oldShuttleComponent = shuttleComponent;

        if (args.ParentChanged)
        {
            oldShuttleComponent = Comp<ShuttleComponent>(args.OldPosition.EntityId);

            // If no parent change doesn't matter for angular.
            if (component.Type == ThrusterType.Angular)
            {
                var angularThrust = component.Thrust * GetInertiaThresholdScale((uid, component), xform);

                oldShuttleComponent.AngularThrust -= angularThrust;
                DebugTools.Assert(oldShuttleComponent.AngularThrusters.Contains(uid));
                oldShuttleComponent.AngularThrusters.Remove(uid);

                shuttleComponent.AngularThrust += angularThrust;
                DebugTools.Assert(!shuttleComponent.AngularThrusters.Contains(uid));
                shuttleComponent.AngularThrusters.Add(uid);
                return;
            }
        }

        if (component.Type == ThrusterType.Linear && (oldDirection != direction || args.ParentChanged))
        {
            UnregisterLinearThruster(uid, component, oldShuttleComponent, oldDirection);
            RegisterLinearThruster(uid, component, shuttleComponent, direction);
            RefreshCenter(oldShuttleComponent);
            if (args.ParentChanged)
                RefreshCenter(shuttleComponent);
        }
    }

    private void OnAnchorChange(EntityUid uid, ThrusterComponent component, ref AnchorStateChangedEvent args)
    {
        if (args.Anchored && CanEnable(uid, component))
        {
            EnableThruster(uid, component);
        }
        else
        {
            DisableThruster(uid, component);
        }
    }

    private void OnThrusterInit(EntityUid uid, ThrusterComponent component, ComponentInit args)
    {
        _ambient.SetAmbience(uid, false);

        if (!component.Enabled)
        {
            return;
        }

        if (CanEnable(uid, component))
        {
            EnableThruster(uid, component);
        }
    }

    private void OnMapInit(Entity<ThrusterComponent> ent, ref MapInitEvent args)
    {
        ent.Comp.NextFire = _timing.CurTime + ent.Comp.FireCooldown;
    }

    private void OnThrusterShutdown(EntityUid uid, ThrusterComponent component, ref ComponentShutdown args)
    {
        DisableThruster(uid, component);
    }

    private void OnPowerChange(EntityUid uid, ThrusterComponent component, ref PowerChangedEvent args)
    {
        if (args.Powered && CanEnable(uid, component))
        {
            EnableThruster(uid, component);
        }
        else
        {
            DisableThruster(uid, component);
        }
    }

    /// <summary>
    /// Tries to enable the thruster and turn it on. If it's already enabled it does nothing.
    /// </summary>
    public void EnableThruster(EntityUid uid, ThrusterComponent component, TransformComponent? xform = null)
    {
        if (component.IsOn ||
            !Resolve(uid, ref xform))
        {
            return;
        }

        if (!TryComp(xform.GridUid, out ShuttleComponent? shuttleComponent))
            return;

        component.IsOn = true;

        // Logger.DebugS("thruster", $"Enabled thruster {uid}");

        switch (component.Type)
        {
            case ThrusterType.Linear:
                var direction = (int)xform.LocalRotation.GetCardinalDir() / 2;

                RegisterLinearThruster(uid, component, shuttleComponent, direction);

                // Don't just add / remove the fixture whenever the thruster fires because perf
                if (TryComp(uid, out PhysicsComponent? physicsComponent) &&
                    component.BurnPoly.Count > 0)
                {
                    var shape = new PolygonShape();
                    shape.Set(component.BurnPoly);
                    _fixtureSystem.TryCreateFixture(uid, shape, BurnFixture, hard: false, collisionLayer: (int)CollisionGroup.FullTileMask, body: physicsComponent);
                }

                break;
            case ThrusterType.Angular:
                shuttleComponent.AngularThrust += component.Thrust * GetInertiaThresholdScale((uid, component), xform);
                DebugTools.Assert(!shuttleComponent.AngularThrusters.Contains(uid));
                shuttleComponent.AngularThrusters.Add(uid);
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }

        if (TryComp(uid, out AppearanceComponent? appearance))
        {
            _appearance.SetData(uid, ThrusterVisualState.State, true, appearance);
        }

        if (_light.TryGetLight(uid, out var pointLightComponent))
        {
            _light.SetEnabled(uid, true, pointLightComponent);
        }

        _ambient.SetAmbience(uid, true);
        RefreshCenter(shuttleComponent);
        UpdatePowerLoad((uid, component));
    }

    private void RegisterLinearThruster(EntityUid uid, ThrusterComponent component, ShuttleComponent shuttle, int forward)
    {
        shuttle.ForwardThrusterCount[forward]++;
        RegisterThrustDirection(uid, component, shuttle, forward, component.Thrust);
        var reverse = GetReverseThrustMultiplier(component, shuttle.FighterReverseThrustEnabled);
        if (reverse > 0f)
            RegisterThrustDirection(uid, component, shuttle, (forward + 2) % 4, component.Thrust * reverse);
    }

    private void UnregisterLinearThruster(EntityUid uid, ThrusterComponent component, ShuttleComponent shuttle, int forward)
    {
        shuttle.ForwardThrusterCount[forward]--;
        UnregisterThrustDirection(uid, component, shuttle, forward, component.Thrust);
        var reverse = GetReverseThrustMultiplier(component, shuttle.FighterReverseThrustEnabled);
        if (reverse > 0f)
            UnregisterThrustDirection(uid, component, shuttle, (forward + 2) % 4, component.Thrust * reverse);
    }

    private static float GetReverseThrustMultiplier(ThrusterComponent thruster, bool fighterPiloted)
    {
        const float fighterReverseMultiplier = 0.5f;
        return fighterPiloted ? Math.Max(thruster.ReverseThrustMultiplier, fighterReverseMultiplier) : thruster.ReverseThrustMultiplier;
    }

    public void SetFighterReverseThrust(ShuttleComponent shuttle, bool enabled)
    {
        if (shuttle.FighterReverseThrustEnabled == enabled)
            return;

        var thrusters = new HashSet<EntityUid>();
        foreach (var direction in shuttle.LinearThrusters)
            thrusters.UnionWith(direction);

        foreach (var uid in thrusters)
        {
            if (!_thrusterQuery.TryComp(uid, out var thruster) || !TryComp(uid, out TransformComponent? xform))
                continue;

            var before = GetReverseThrustMultiplier(thruster, shuttle.FighterReverseThrustEnabled);
            var after = GetReverseThrustMultiplier(thruster, enabled);
            if (before == after)
                continue;

            var forward = (int) xform.LocalRotation.GetCardinalDir() / 2;
            var reverseDirection = (forward + 2) % 4;
            if (before <= 0f)
                RegisterThrustDirection(uid, thruster, shuttle, reverseDirection, thruster.Thrust * after);
            else if (after <= 0f)
                UnregisterThrustDirection(uid, thruster, shuttle, reverseDirection, thruster.Thrust * before);
            else
                shuttle.LinearThrust[reverseDirection] += thruster.Thrust * (after - before);
        }

        shuttle.FighterReverseThrustEnabled = enabled;
        RefreshCenter(shuttle);
    }

    private void RegisterThrustDirection(EntityUid uid, ThrusterComponent component, ShuttleComponent shuttle, int index, float thrust)
    {
        var direction = (DirectionFlag)(1 << index);
        shuttle.LinearThrust[index] += thrust;
        DebugTools.Assert(!shuttle.LinearThrusters[index].Contains(uid));
        shuttle.LinearThrusters[index].Add(uid);
        SetLinearFiringDirection(uid, component, direction, (shuttle.ThrustDirections & direction) != 0);
    }

    private void UnregisterThrustDirection(EntityUid uid, ThrusterComponent component, ShuttleComponent shuttle, int index, float thrust)
    {
        shuttle.LinearThrust[index] -= thrust;
        DebugTools.Assert(shuttle.LinearThrusters[index].Contains(uid));
        shuttle.LinearThrusters[index].Remove(uid);
        if (shuttle.LinearThrusters[index].Count == 0)
            shuttle.LinearThrust[index] = 0f;
        SetLinearFiringDirection(uid, component, (DirectionFlag)(1 << index), false);
    }

    /// <summary>
    /// Refreshes the thrust-weighted center for each movement direction.
    /// </summary>
    private void RefreshCenter(ShuttleComponent shuttle)
    {
        for (var index = 0; index < shuttle.LinearThrusters.Length; index++)
        {
            var weightedCenter = Vector2.Zero;
            foreach (var ent in shuttle.LinearThrusters[index])
            {
                if (!_thrusterQuery.TryGetComponent(ent, out var thruster) || !TryComp(ent, out TransformComponent? xform))
                    continue;

                var forward = (int)xform.LocalRotation.GetCardinalDir() / 2;
                var thrust = index == forward
                    ? thruster.Thrust
                    : thruster.Thrust * GetReverseThrustMultiplier(thruster, shuttle.FighterReverseThrustEnabled);
                weightedCenter += xform.LocalPosition * thrust;
            }

            var totalThrust = shuttle.LinearThrust[index];
            shuttle.CenterOfThrust[index] = totalThrust > 0f ? weightedCenter / totalThrust : Vector2.Zero;
        }
    }

    public void DisableThruster(EntityUid uid, ThrusterComponent component, TransformComponent? xform = null, Angle? angle = null)
    {
        if (!Resolve(uid, ref xform)) return;
        DisableThruster(uid, component, xform.GridUid, xform, angle);
    }

    /// <summary>
    /// Tries to disable the thruster.
    /// </summary>
    public void DisableThruster(EntityUid uid, ThrusterComponent component, EntityUid? gridId, TransformComponent? xform = null, Angle? angle = null)
    {
        if (!component.IsOn ||
            !Resolve(uid, ref xform))
        {
            return;
        }

        if (!TryComp(gridId, out ShuttleComponent? shuttleComponent))
            return;

        component.IsOn = false;

        // Logger.DebugS("thruster", $"Disabled thruster {uid}");

        switch (component.Type)
        {
            case ThrusterType.Linear:
                angle ??= xform.LocalRotation;
                var direction = (int)angle.Value.GetCardinalDir() / 2;

                UnregisterLinearThruster(uid, component, shuttleComponent, direction);
                break;
            case ThrusterType.Angular:
                shuttleComponent.AngularThrust -= component.Thrust * GetInertiaThresholdScale((uid, component), xform);
                DebugTools.Assert(shuttleComponent.AngularThrusters.Contains(uid));
                shuttleComponent.AngularThrusters.Remove(uid);
                break;
            default:
                throw new ArgumentOutOfRangeException();
        }

        if (TryComp(uid, out AppearanceComponent? appearance))
        {
            _appearance.SetData(uid, ThrusterVisualState.State, false, appearance);
        }

        if (_light.TryGetLight(uid, out var pointLightComponent))
        {
            _light.SetEnabled(uid, false, pointLightComponent);
        }

        _ambient.SetAmbience(uid, false);

        if (TryComp(uid, out PhysicsComponent? physicsComponent))
        {
            _fixtureSystem.DestroyFixture(uid, BurnFixture, body: physicsComponent);
        }

        component.Colliding.Clear();
        RefreshCenter(shuttleComponent);
        UpdatePowerLoad((uid, component));
    }

    public bool CanEnable(EntityUid uid, ThrusterComponent component)
    {
        if (!component.Enabled)
            return false;

        if (component.LifeStage > ComponentLifeStage.Running)
            return false;

        var xform = Transform(uid);

        if (!xform.Anchored || !this.IsPowered(uid, EntityManager))
        {
            return false;
        }

        if (!component.RequireSpace)
            return true;

        return NozzleExposed(xform);
    }

    private bool NozzleExposed(TransformComponent xform)
    {
        if (xform.GridUid == null)
            return true;

        var (x, y) = xform.LocalPosition + xform.LocalRotation.Opposite().ToWorldVec();
        var mapGrid = Comp<MapGridComponent>(xform.GridUid.Value);
        var tile = _mapSystem.GetTileRef(xform.GridUid.Value, mapGrid, new Vector2i((int)Math.Floor(x), (int)Math.Floor(y)));

        return _turf.IsSpace(tile);
    }

    #region Burning

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<ThrusterComponent>();
        var curTime = _timing.CurTime;

        while (query.MoveNext(out var comp))
        {
            if (comp.NextFire > curTime)
                continue;

            comp.NextFire += comp.FireCooldown;

            if (!comp.Firing || comp.Colliding.Count == 0 || comp.Damage == null)
                continue;

            foreach (var uid in comp.Colliding.ToArray())
            {
                _damageable.TryChangeDamage(uid, comp.Damage);
            }
        }
    }

    private void OnStartCollide(EntityUid uid, ThrusterComponent component, ref StartCollideEvent args)
    {
        if (args.OurFixtureId != BurnFixture)
            return;

        component.Colliding.Add(args.OtherEntity);
    }

    private void OnEndCollide(EntityUid uid, ThrusterComponent component, ref EndCollideEvent args)
    {
        if (args.OurFixtureId != BurnFixture)
            return;

        component.Colliding.Remove(args.OtherEntity);
    }

    /// <summary>
    /// Considers a thrust direction as being active.
    /// </summary>
    public void EnableLinearThrustDirection(ShuttleComponent component, DirectionFlag direction)
    {
        if ((component.ThrustDirections & direction) != 0x0)
            return;

        component.ThrustDirections |= direction;

        var index = GetFlagIndex(direction);

        foreach (var uid in component.LinearThrusters[index])
        {
            if (!_thrusterQuery.TryGetComponent(uid, out var comp))
                continue;

            SetLinearFiringDirection(uid, comp, direction, true);
        }
    }

    /// <summary>
    /// Disables a thrust direction.
    /// </summary>
    public void DisableLinearThrustDirection(ShuttleComponent component, DirectionFlag direction)
    {
        if ((component.ThrustDirections & direction) == 0x0)
            return;

        component.ThrustDirections &= ~direction;

        var index = GetFlagIndex(direction);

        foreach (var uid in component.LinearThrusters[index])
        {
            if (!_thrusterQuery.TryGetComponent(uid, out var comp))
                continue;

            SetLinearFiringDirection(uid, comp, direction, false);
        }
    }

    private void SetLinearFiringDirection(EntityUid uid, ThrusterComponent component, DirectionFlag direction, bool firing)
    {
        if (firing)
            component.FiringDirections |= direction;
        else
            component.FiringDirections &= ~direction;

        var active = component.FiringDirections != DirectionFlag.None;
        if (component.Firing == active)
            return;

        component.Firing = active;
        _appearanceQuery.TryGetComponent(uid, out var appearance);
        _appearance.SetData(uid, ThrusterVisualState.Thrusting, active, appearance);
    }

    public void DisableLinearThrusters(ShuttleComponent component)
    {
        foreach (DirectionFlag dir in Enum.GetValues(typeof(DirectionFlag)))
        {
            DisableLinearThrustDirection(component, dir);
        }

        DebugTools.Assert(component.ThrustDirections == DirectionFlag.None);
    }

    public void SetAngularThrustVisualState(ShuttleComponent component, bool on)
    {
        if (on)
        {
            foreach (var uid in component.AngularThrusters)
            {
                if (!_thrusterQuery.TryGetComponent(uid, out var comp))
                    continue;

                _appearanceQuery.TryGetComponent(uid, out var appearance);
                comp.Firing = true;
                _appearance.SetData(uid, ThrusterVisualState.Thrusting, true, appearance);
            }
        }
        else
        {
            foreach (var uid in component.AngularThrusters)
            {
                if (!_thrusterQuery.TryGetComponent(uid, out var comp))
                    continue;

                _appearanceQuery.TryGetComponent(uid, out var appearance);
                comp.Firing = false;
                _appearance.SetData(uid, ThrusterVisualState.Thrusting, false, appearance);
            }
        }
    }

    #endregion

    public float GetInertiaThresholdScale(Entity<ThrusterComponent> ent, TransformComponent? xform = null, PhysicsComponent? physComp = null)
    {
        if (!Resolve(ent.Owner, ref xform) ||
            xform.GridUid == null ||
            !Resolve(xform.GridUid.Value, ref physComp))
            return 1f;

        // Throttles linearly up to the threshold
        return physComp.Inertia / MathF.Max(physComp.Inertia, ent.Comp.InertiaThreshold);
    }

    private int GetFlagIndex(DirectionFlag flag)
    {
        return (int)Math.Log2((int)flag);
    }
}
