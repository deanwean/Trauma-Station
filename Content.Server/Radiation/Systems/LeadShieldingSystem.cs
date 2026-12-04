// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Radiation.Components;
using Content.Shared.Radiation.Components;
using Content.Shared.Wall;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;

namespace Content.Server.Radiation.Systems;

/// <summary>
/// Keeps shielding attached to its supporting wall and updates trim on adjacent panels.
/// </summary>
public sealed partial class LeadShieldingSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private RadiationSystem _radiation = default!;

    private readonly HashSet<(EntityUid Grid, Vector2i Tile)> _dirtyTiles = new();

    public override void Initialize()
    {
        UpdatesBefore.Add(typeof(RadiationSystem));
        SubscribeLocalEvent<LeadShieldingComponent, ComponentStartup>(OnShieldingStartup);
        SubscribeLocalEvent<LeadShieldingComponent, AnchorStateChangedEvent>(OnShieldingAnchorChanged);
        SubscribeLocalEvent<LeadShieldingComponent, MoveEvent>(OnShieldingMoved);
        SubscribeLocalEvent<LeadShieldingComponent, EntityTerminatingEvent>(OnShieldingTerminating);
        SubscribeLocalEvent<WallComponent, AnchorStateChangedEvent>(OnWallAnchorChanged);
        SubscribeLocalEvent<WallComponent, EntityTerminatingEvent>(OnWallTerminating);
    }

    private void OnShieldingStartup(Entity<LeadShieldingComponent> ent, ref ComponentStartup args)
        => DirtyAt(Transform(ent).Coordinates);

    private void OnShieldingAnchorChanged(Entity<LeadShieldingComponent> ent, ref AnchorStateChangedEvent args)
        => DirtyAt(args.Transform.Coordinates);

    private void OnShieldingMoved(Entity<LeadShieldingComponent> ent, ref MoveEvent args)
    {
        if (!args.Component.Anchored)
            return;

        // A grid split can reparent anchored fixtures without toggling their anchored state.
        if (!args.OnlyRotation && TryComp<RadiationBlockerComponent>(ent, out var blocker))
            _radiation.SetEnabled(ent, false, blocker);

        DirtyAt(args.OldPosition);
        DirtyAt(args.NewPosition);
    }

    private void OnShieldingTerminating(Entity<LeadShieldingComponent> ent, ref EntityTerminatingEvent args)
        => DirtyAt(Transform(ent).Coordinates);

    private void OnWallAnchorChanged(Entity<WallComponent> ent, ref AnchorStateChangedEvent args)
    {
        if (!args.Anchored)
            DirtyAt(args.Transform.Coordinates);
    }

    private void OnWallTerminating(Entity<WallComponent> ent, ref EntityTerminatingEvent args)
        => DirtyAt(Transform(ent).Coordinates);

    private void DirtyAt(EntityCoordinates position)
    {
        if (!TryComp<MapGridComponent>(position.EntityId, out var grid) || TerminatingOrDeleted(position.EntityId))
            return;

        var tile = _map.TileIndicesFor(position.EntityId, grid, position);
        _dirtyTiles.Add((position.EntityId, tile));
        _dirtyTiles.Add((position.EntityId, tile + Vector2i.Left));
        _dirtyTiles.Add((position.EntityId, tile + Vector2i.Right));
        _dirtyTiles.Add((position.EntityId, tile + Vector2i.Up));
        _dirtyTiles.Add((position.EntityId, tile + Vector2i.Down));
    }

    public override void Update(float frameTime)
    {
        foreach (var (gridUid, tile) in _dirtyTiles)
        {
            if (TryComp<MapGridComponent>(gridUid, out var grid))
                UpdateTile(gridUid, grid, tile);
        }

        _dirtyTiles.Clear();
    }

    private void UpdateTile(EntityUid gridUid, MapGridComponent grid, Vector2i tile)
    {
        var occupied = 0;
        foreach (var uid in _map.GetAnchoredEntities(gridUid, grid, tile))
        {
            if (!TryComp<LeadShieldingComponent>(uid, out var panel) || IsLeaving(uid))
                continue;

            var rotation = Transform(uid).LocalRotation.GetCardinalDir();
            // Cardinal direction indices are even, so corners use the slots between them.
            var slot = 1 << ((int) rotation + (panel.Corner ? 1 : 0));
            var supported = HasWall(gridUid, grid, tile);
            TryComp<RadiationBlockerComponent>(uid, out var blocker);
            if (!supported || (occupied & slot) != 0)
            {
                if (blocker != null)
                    _radiation.SetEnabled(uid, false, blocker);

                // This also resolves builds on the same face that started at the same time.
                var dropPosition = Transform(uid).Coordinates;
                Spawn("SheetLead1", dropPosition);
                Spawn("SheetLead1", dropPosition);
                QueueDel(uid);
                continue;
            }

            occupied |= slot;
            if (blocker == null)
                continue;

            _radiation.SetEnabled(uid, true, blocker);
            if (panel.Corner)
                continue;

            var facing = LeadShieldingComponent.Facing(rotation);
            var right = LeadShieldingComponent.RightOf(facing);
            _appearance.SetData(uid, LeadShieldingVisuals.LeftCap, !Connects(gridUid, grid, tile, facing, -right));
            _appearance.SetData(uid, LeadShieldingVisuals.RightCap, !Connects(gridUid, grid, tile, facing, right));
        }
    }

    private bool Connects(EntityUid gridUid, MapGridComponent grid, Vector2i tile, Vector2i facing, Vector2i side)
    {
        var adjacent = tile + side;
        foreach (var uid in _map.GetAnchoredEntities(gridUid, grid, adjacent))
        {
            if (!TryComp<LeadShieldingComponent>(uid, out var panel) ||
                !HasComp<RadiationBlockerComponent>(uid) || IsLeaving(uid))
            {
                continue;
            }

            var neighborFacing = LeadShieldingComponent.Facing(Transform(uid).LocalRotation.GetCardinalDir());
            // Inside corners occupy the vertex between the room-facing edge and its right-hand edge.
            var matches = panel.Corner
                ? neighborFacing + LeadShieldingComponent.RightOf(neighborFacing) == facing - side
                : neighborFacing == facing;
            if (matches && HasWall(gridUid, grid, adjacent))
                return true;
        }

        return false;
    }

    private bool HasWall(EntityUid gridUid, MapGridComponent grid, Vector2i tile)
    {
        foreach (var uid in _map.GetAnchoredEntities(gridUid, grid, tile))
        {
            if (HasComp<WallComponent>(uid) && !IsLeaving(uid))
                return true;
        }

        return false;
    }

    private bool IsLeaving(EntityUid uid) => TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid);
}
