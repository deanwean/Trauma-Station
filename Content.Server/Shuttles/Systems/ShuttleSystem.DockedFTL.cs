using System.Linq;
using System.Numerics;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleSystem
{
    private void InitializeDockedFTL()
    {
        SubscribeLocalEvent<DockedFTLGroupComponent, ComponentShutdown>(OnDockedFTLShutdown);
    }

    public bool TryGetDockedFTLGroup(EntityUid lead, EntityUid console, EntityCoordinates destination,
        Angle angle, MapId map, out HashSet<EntityUid>? ships)
    {
        ships = null;
        var carrier = Comp<ShuttleComponent>(lead).DockedFTLCarrier;
        var formation = GetDockedFTLFormation(lead, carrier);
        if (formation.Count == 1)
            return true;

        if (!CanCarryDockedFormation(lead, formation, carrier) || _mapGridQuery.HasComp(_mapSystem.GetMap(map)) ||
            !destination.IsValid(EntityManager) || !double.IsFinite(angle.Theta))
            return false;

        // The carrier authorizes the destination. A towed vessel does not run its own navigation or launch checks.
        if (!carrier && formation.Any(ship => ship != lead && !CanFTLTo(ship, map, console)))
            return false;

        var position = _transform.ToMapCoordinates(destination).Position;
        var destinationCenter = position + angle.RotateVec(_physicsQuery.Comp(lead).LocalCenter);
        if (Vector2.DistanceSquared(_mapSystem.GetGridPosition(lead), destinationCenter) > FTLRange * FTLRange)
            return false;

        var poses = GetFormationPoses(lead, formation);
        // Voyager can need more space than the console's single-grid preview. Find a nearby clear point now
        // and repeat the same search at arrival in case traffic has moved.
        if (carrier ? !TryFindDockedLanding(poses, destination, angle, out _) :
            !DockedLandingClear(poses, map, position, angle))
            return false;

        ships = formation;
        return true;
    }

    private HashSet<EntityUid> GetDockedFTLFormation(EntityUid lead, bool carrier)
    {
        var ships = new HashSet<EntityUid> { lead };
        var pending = new Queue<EntityUid>();
        pending.Enqueue(lead);
        while (pending.TryDequeue(out var grid))
        {
            foreach (var dock in _dockSystem.GetDocks(grid))
            {
                if (dock.Comp.DockJoint == null || !TryComp<DockingComponent>(dock.Comp.DockedWith, out var pairedDock) ||
                    pairedDock.DockedWith != dock.Owner || !TryComp(dock.Comp.DockedWith, out TransformComponent? transform) ||
                    transform.MapID != Transform(lead).MapID || transform.GridUid is not { } other ||
                    !_physicsQuery.TryComp(other, out var body) || body.BodyType != BodyType.Dynamic ||
                    !TryComp<ShuttleComponent>(other, out var shuttle) || !shuttle.Enabled ||
                    (!carrier && (HasComp<PreventPilotComponent>(other) || HasComp<PreventFTLComponent>(other))) || !ships.Add(other))
                    continue;

                pending.Enqueue(other);
            }
        }

        return ships;
    }

    private bool CanCarryDockedFormation(EntityUid lead, HashSet<EntityUid> formation, bool carrier)
    {
        if (!carrier && formation.Count != 2)
            return false;

        var mass = _physicsQuery.Comp(lead).Mass;
        foreach (var ship in formation)
        {
            if (ship == lead)
                continue;

            if (Paused(ship) || Comp<ShuttleComponent>(ship).DockedFTLCarrier)
                return false;

            if (carrier)
            {
                // A cooling-down passenger can be towed. An independent jump already underway cannot be interrupted.
                if (TryComp<FTLComponent>(ship, out var ftl) && ftl.State != FTLState.Cooldown)
                    return false;
            }
            else if (!CanFTL(ship, out _))
            {
                return false;
            }

            mass += _physicsQuery.Comp(ship).Mass;
        }

        // The carrier's own mass is checked by CanFTL. Its towing capability is independent of the solo mass cap.
        return carrier || FTLMassLimit <= 0f || mass <= FTLMassLimit;
    }

    private void SetupDockedFTL(EntityUid lead, HashSet<EntityUid> formation)
    {
        var group = AddComp<DockedFTLGroupComponent>(lead);
        group.Poses = GetFormationPoses(lead, formation);
        foreach (var uid in formation)
        {
            if (uid == lead)
                continue;

            AddComp<DockedFTLPassengerComponent>(uid);
            EnsureComp<FTLComponent>(uid).State = FTLState.Starting;
            _thruster.DisableLinearThrusters(Comp<ShuttleComponent>(uid));
            _thruster.SetAngularThrustVisualState(Comp<ShuttleComponent>(uid), false);
        }

        foreach (var uid in formation)
            _dockSystem.UndockDocks(uid, formation);
    }

    private Dictionary<EntityUid, DockedFTLPose> GetFormationPoses(EntityUid lead, IEnumerable<EntityUid> ships)
    {
        var poses = new Dictionary<EntityUid, DockedFTLPose>();
        var (leadPosition, leadAngle) = _transform.GetWorldPositionRotation(lead);
        foreach (var ship in ships)
        {
            var (position, angle) = _transform.GetWorldPositionRotation(ship);
            poses.Add(ship, new DockedFTLPose((-leadAngle).RotateVec(position - leadPosition), angle - leadAngle));
        }

        return poses;
    }

    private static Box2 GetDockedHull(Box2 bounds, Vector2 offset, Angle rotation)
        => (Matrix3x2.CreateRotation((float) rotation.Theta) * Matrix3x2.CreateTranslation(offset)).TransformBox(bounds);

    private Box2 CaptureDockedFTLBounds(EntityUid lead, Box2 bounds)
    {
        if (!TryComp<DockedFTLGroupComponent>(lead, out var group))
            return bounds;

        var connected = GetDockedFTLFormation(lead, Comp<ShuttleComponent>(lead).DockedFTLCarrier);
        foreach (var (ship, _) in group.Poses)
        {
            if (!connected.Contains(ship))
            {
                RemComp<DockedFTLGroupComponent>(lead);
                return bounds;
            }
        }

        var leadXform = Transform(lead);
        group.Origin = new EntityCoordinates(leadXform.MapUid!.Value, _transform.GetWorldPosition(leadXform));
        group.OriginAngle = _transform.GetWorldRotation(leadXform);
        group.Poses = GetFormationPoses(lead, group.Poses.Keys);
        foreach (var (ship, pose) in group.Poses)
        {
            if (ship == lead)
                continue;

            DoTheDinosaur(Transform(ship));
            bounds = bounds.Union(GetDockedHull(_mapGridQuery.Comp(ship).LocalAABB, pose.Offset, pose.Rotation));
        }

        return bounds;
    }

    private void MoveDockedFTLPassengers(EntityUid lead, EntityCoordinates coordinates, Angle angle, Vector2 velocity, bool departing)
    {
        if (!TryComp<DockedFTLGroupComponent>(lead, out var group))
            return;

        var ships = group.Poses.Keys.ToHashSet();
        foreach (var (ship, pose) in group.Poses)
        {
            if (ship == lead || !TryComp<ShuttleComponent>(ship, out var shuttle))
                continue;

            var xform = Transform(ship);
            var oldMatrix = _transform.GetWorldMatrix(xform);
            var oldMap = xform.MapUid;
            _transform.SetCoordinates(ship, xform, coordinates.Offset(angle.RotateVec(pose.Offset)), rotation: angle + pose.Rotation);
            if (departing)
                LeaveNoFTLBehind((ship, xform), oldMatrix, oldMap);

            Enable(ship, shuttle: shuttle);
            _physics.SetLinearVelocity(ship, velocity);
            _physics.SetAngularVelocity(ship, 0f);
            if (departing)
            {
                var ftl = Comp<FTLComponent>(lead);
                var target = ftl.TargetCoordinates.Offset(ftl.TargetAngle.RotateVec(pose.Offset));
                var ev = new FTLStartedEvent(ship, target, oldMap, oldMatrix, oldMatrix.Rotation());
                RaiseLocalEvent(ship, ref ev, true);
            }
        }

        // Let the two map changes reach clients before recreating the welds.
        var map = Transform(lead).MapID;
        Timer.Spawn(TimeSpan.FromSeconds(0.2), () =>
        {
            foreach (var ship in ships)
            {
                if (TryComp(ship, out TransformComponent? transform) && transform.MapID == map)
                    _dockSystem.RebuildDockJoints(ship, ships);
            }
        });
    }

    private void SetFTLDockBolts(EntityUid lead, bool enabled)
    {
        if (!TryComp<DockedFTLGroupComponent>(lead, out var group))
        {
            _dockSystem.SetDockBolts(lead, enabled);
            return;
        }

        var ships = group.Poses.Keys.ToHashSet();
        foreach (var ship in ships)
        {
            if (Exists(ship))
                _dockSystem.SetDockBolts(ship, enabled, ships);
        }
    }

    private void SyncDockedFTL(EntityUid lead, FTLComponent ftl)
    {
        if (!TryComp<DockedFTLGroupComponent>(lead, out var group))
            return;

        foreach (var (ship, pose) in group.Poses)
        {
            if (ship == lead || !TryComp<FTLComponent>(ship, out var passenger))
                continue;

            passenger.State = ftl.State;
            passenger.StateTime = ftl.StateTime;
            passenger.TargetCoordinates = ftl.TargetCoordinates.Offset(ftl.TargetAngle.RotateVec(pose.Offset));
            passenger.TargetAngle = ftl.TargetAngle + pose.Rotation;
            if (ftl.State == FTLState.Cooldown)
            {
                var ev = new FTLCompletedEvent(ship, Transform(lead).MapUid!.Value);
                RaiseLocalEvent(ship, ref ev, true);
            }

            _console.RefreshShuttleConsoles(ship);
        }

        if (ftl.State == FTLState.Cooldown)
            RemComp<DockedFTLGroupComponent>(lead);
    }

    private bool DockedLandingClear(Dictionary<EntityUid, DockedFTLPose> poses, MapId map, Vector2 position, Angle angle)
    {
        var grids = new List<Entity<MapGridComponent>>();
        foreach (var (ship, pose) in poses)
        {
            if (!_mapGridQuery.TryComp(ship, out var grid))
                continue;

            var bounds = GetDockedHull(grid.LocalAABB, position + angle.RotateVec(pose.Offset), angle + pose.Rotation);
            grids.Clear();
            Maps.FindGridsIntersecting(map, bounds.Enlarged(2f * FTLBufferRange), ref grids, includeMap: true);
            if (grids.Any(other => !poses.ContainsKey(other.Owner)))
                return false;

            var exclusions = AllEntityQuery<FTLExclusionComponent, TransformComponent>();
            while (exclusions.MoveNext(out var exclusion, out var xform))
            {
                if (!exclusion.Enabled || xform.MapID != map)
                    continue;

                var center = _transform.GetWorldPosition(xform);
                if (Vector2.DistanceSquared(bounds.ClosestPoint(center), center) <= exclusion.Range * exclusion.Range)
                    return false;
            }
        }

        return true;
    }

    private bool TryArriveDockedFTL(EntityUid lead, DockedFTLGroupComponent group, FTLComponent ftl, out MapId map)
    {
        var angle = ftl.TargetAngle;
        if (!TryFindDockedLanding(group.Poses, ftl.TargetCoordinates, angle, out var landing))
        {
            angle = group.OriginAngle;
            if (!TryFindDockedLanding(group.Poses, group.Origin, angle, out landing))
            {
                map = MapId.Nullspace;
                return false;
            }
        }

        map = _transform.GetMapId(landing);
        foreach (var ship in group.Poses.Keys)
        {
            if (ship != lead && TryComp(ship, out TransformComponent? xform))
                DoTheDinosaur(xform);
        }

        _transform.SetCoordinates(lead, Transform(lead), landing, rotation: angle);
        MoveDockedFTLPassengers(lead, landing, angle, Vector2.Zero, departing: false);
        return true;
    }

    private bool TryFindDockedLanding(Dictionary<EntityUid, DockedFTLPose> poses, EntityCoordinates destination,
        Angle angle, out EntityCoordinates landing)
    {
        landing = EntityCoordinates.Invalid;
        if (!destination.IsValid(EntityManager) || !TryComp(destination.EntityId, out TransformComponent? xform) ||
            xform.MapUid is not { } mapUid || _mapGridQuery.HasComp(mapUid) || HasComp<FTLMapComponent>(mapUid))
            return false;

        var position = _transform.ToMapCoordinates(destination).Position;
        if (DockedLandingClear(poses, xform.MapID, position, angle))
        {
            landing = new EntityCoordinates(mapUid, position);
            return true;
        }

        var bounds = Box2.UnitCentered;
        foreach (var (ship, pose) in poses)
        {
            if (_mapGridQuery.TryComp(ship, out var grid))
                bounds = bounds.Union(GetDockedHull(grid.LocalAABB, pose.Offset, pose.Rotation));
        }

        var step = bounds.MaxDimension / 2f + 2f * FTLBufferRange;
        for (var ring = 1; ring <= 6; ring++)
        {
            for (var i = 0; i < 8; i++)
            {
                var candidate = position + Angle.FromDegrees(i * 45).ToVec() * (step * ring);
                if (!DockedLandingClear(poses, xform.MapID, candidate, angle))
                    continue;

                landing = new EntityCoordinates(mapUid, candidate);
                return true;
            }
        }

        return false;
    }

    private void OnDockedFTLShutdown(Entity<DockedFTLGroupComponent> ent, ref ComponentShutdown args)
    {
        var group = ent.Comp;
        foreach (var (ship, pose) in group.Poses)
        {
            if (ship == ent.Owner || !Exists(ship) || Terminating(ship))
                continue;

            RemComp<DockedFTLPassengerComponent>(ship);
            if (!TryComp<FTLComponent>(ship, out var ftl))
                continue;

            if (ftl.State != FTLState.Cooldown && group.Origin.IsValid(EntityManager) && HasComp<FTLMapComponent>(Transform(ship).MapUid))
            {
                var origin = group.Origin.Offset(group.OriginAngle.RotateVec(pose.Offset));
                if (TryGetFTLProximity(ship, origin, out var landing, out _))
                    _transform.SetCoordinates(ship, Transform(ship), landing, rotation: group.OriginAngle + pose.Rotation);
            }

            // Scheduled round shuttles must resume their own launch immediately after the carrier arrives.
            if (ftl.State != FTLState.Cooldown || HasComp<ArrivalsShuttleComponent>(ship) ||
                HasComp<EmergencyShuttleComponent>(ship) || HasComp<EscapePodComponent>(ship))
                RemComp<FTLComponent>(ship);

            _console.RefreshShuttleConsoles(ship);
        }
    }
}
