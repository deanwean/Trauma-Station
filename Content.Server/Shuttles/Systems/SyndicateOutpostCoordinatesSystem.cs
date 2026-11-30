// SPDX-License-Identifier: AGPL-3.0-or-later

using Content.Server.Shuttles.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Tag;
using Robust.Shared.Prototypes;

namespace Content.Server.Shuttles.Systems;

public sealed partial class SyndicateOutpostCoordinatesSystem : EntitySystem
{
    [Dependency] private TagSystem _tags = default!;

    private static readonly ProtoId<TagPrototype> DiscTag = "SyndicateOutpostCoordinatesDisk";
    private EntityUid? _targetMap;

    public override void Initialize()
    {
        SubscribeLocalEvent<SyndicateOutpostFtlComponent, MapInitEvent>(OnOutpostInit);
        SubscribeLocalEvent<SyndicateOutpostFtlComponent, ComponentShutdown>(OnOutpostShutdown);
    }

    private void OnOutpostInit(EntityUid uid, SyndicateOutpostFtlComponent component, MapInitEvent args)
    {
        _targetMap = uid;
        UpdateDiscs();
    }

    private void OnOutpostShutdown(EntityUid uid, SyndicateOutpostFtlComponent component, ComponentShutdown args)
    {
        if (_targetMap != uid)
            return;

        _targetMap = null;
        var maps = AllEntityQuery<SyndicateOutpostFtlComponent>();
        while (maps.MoveNext(out var map, out _))
        {
            if (map == uid || TerminatingOrDeleted(map))
                continue;

            _targetMap = map;
            break;
        }

        UpdateDiscs();
    }

    private void UpdateDiscs()
    {
        var disks = AllEntityQuery<ShuttleDestinationCoordinatesComponent>();
        while (disks.MoveNext(out var disc, out var coordinates))
        {
            if (!TerminatingOrDeleted(disc))
                SetDiscDestination(disc, coordinates);
        }
    }

    internal void SetDiscDestination(EntityUid disc, ShuttleDestinationCoordinatesComponent coordinates)
    {
        if (coordinates.Destination == _targetMap || !_tags.HasTag(disc, DiscTag))
            return;

        coordinates.Destination = _targetMap;
        Dirty(disc, coordinates);
    }
}
