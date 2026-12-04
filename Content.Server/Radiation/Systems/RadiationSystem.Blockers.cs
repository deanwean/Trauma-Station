using Content.Server.Radiation.Components;
using Content.Shared.Doors;
using Content.Shared.Doors.Components;
using Robust.Shared.Map.Components;

namespace Content.Server.Radiation.Systems;

// create and update map of radiation blockers
public partial class RadiationSystem
{
    private void InitRadBlocking()
    {
        SubscribeLocalEvent<RadiationBlockerComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<RadiationBlockerComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<RadiationBlockerComponent, AnchorStateChangedEvent>(OnAnchorChanged);

        SubscribeLocalEvent<RadiationBlockerComponent, DoorStateChangedEvent>(OnDoorChanged);

        SubscribeLocalEvent<RadiationGridResistanceComponent, EntityTerminatingEvent>(OnGridRemoved);
    }

    private void OnInit(EntityUid uid, RadiationBlockerComponent component, ComponentInit args)
    {
        if (!component.Enabled)
            return;
        AddTile(uid, component);
    }

    private void OnShutdown(EntityUid uid, RadiationBlockerComponent component, ref ComponentShutdown args)
    {
        RemoveTile(component); // Trauma - unregister blockers on destruction or component removal
    }

    private void OnAnchorChanged(EntityUid uid, RadiationBlockerComponent component, ref AnchorStateChangedEvent args)
    {
        if (args.Anchored)
        {
            AddTile(uid, component);
        }
        else
        {
            RemoveTile(component); // Trauma
        }
    }

    private void OnDoorChanged(EntityUid uid, RadiationBlockerComponent component, DoorStateChangedEvent args)
    {
        switch (args.State)
        {
            case DoorState.Open:
                SetEnabled(uid, false, component);
                break;
            case DoorState.Closed:
                SetEnabled(uid, true, component);
                break;
        }
    }

    private void OnGridRemoved(EntityUid uid, RadiationGridResistanceComponent component, ref EntityTerminatingEvent args)
    {
        // grid is about to be removed - lets delete grid component first
        // this should save a bit performance when blockers will be deleted
        RemComp(uid, component);
    }

    public void SetEnabled(EntityUid uid, bool isEnabled, RadiationBlockerComponent? component = null)
    {
        if (!Resolve(uid, ref component))
            return;
        if (isEnabled == component.Enabled)
            return;
        component.Enabled = isEnabled;

        if (!component.Enabled)
            RemoveTile(component); // Trauma
        else
            AddTile(uid, component);
    }

    private void AddTile(EntityUid uid, RadiationBlockerComponent component)
    {
        // check that last position was removed
        if (component.CurrentPosition != null)
        {
            RemoveTile(component); // Trauma
        }

        // check if entity even provide some rad protection
        if (!component.Enabled || (!component.BlocksAllRadiation && component.RadResistance <= 0)) // Trauma
            return;

        // check if it's on a grid
        var trs = Transform(uid);
        if (!trs.Anchored || !TryComp(trs.GridUid, out MapGridComponent? grid))
            return;

        // save resistance into rad protection grid
        var gridId = trs.GridUid.Value;
        var tilePos = _maps.TileIndicesFor((trs.GridUid.Value, grid), trs.Coordinates);
        UpdateTile((gridId, EnsureComp<RadiationGridResistanceComponent>(gridId)), tilePos, component, 1); // Trauma

        // and remember it as last valid position
        component.CurrentPosition = (gridId, tilePos);
    }

    // <Trauma>
    private void RemoveTile(RadiationBlockerComponent component)
    {
        if (component.CurrentPosition is not { } position)
            return;

        component.CurrentPosition = null;
        var (gridUid, tile) = position;
        if (TryComp<RadiationGridResistanceComponent>(gridUid, out var resistance))
            UpdateTile((gridUid, resistance), tile, component, -1);
    }

    private void UpdateTile(Entity<RadiationGridResistanceComponent> grid, Vector2i tile,
        RadiationBlockerComponent blocker, int change)
    {
        var tiles = grid.Comp.ResistancePerTile;
        var (resistance, fullBlockers) = tiles.GetValueOrDefault(tile);
        if (blocker.BlocksAllRadiation)
            fullBlockers += change;
        else
            resistance += blocker.RadResistance * change;

        if (resistance > 0 || fullBlockers > 0)
        {
            tiles[tile] = (resistance, fullBlockers);
            return;
        }

        tiles.Remove(tile);
        if (tiles.Count == 0)
            RemComp(grid.Owner, grid.Comp);
    }
    // </Trauma>
}
