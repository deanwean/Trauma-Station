// SPDX-License-Identifier: AGPL-3.0-or-later

using System.Numerics;
using Content.Shared.Radiation.Components;
using Content.Shared.Wall;
using JetBrains.Annotations;
using Robust.Shared.Map;

namespace Content.Shared.Construction.Conditions;

[UsedImplicitly, DataDefinition]
public sealed partial class LeadShieldingPlacement : IConstructionCondition
{
    [DataField]
    public bool Corner;

    public bool Condition(EntityUid user, EntityCoordinates location, Direction direction)
    {
        var entities = IoCManager.Resolve<IEntityManager>();
        var maps = entities.System<SharedMapSystem>();
        var transforms = entities.System<SharedTransformSystem>();
        var target = transforms.ToMapCoordinates(location);
        if (!maps.TryFindGridAt(target, out var gridUid, out var grid))
            return false;

        var tile = maps.TileIndicesFor(gridUid, grid, target);
        var facing = LeadShieldingComponent.Facing(direction);
        var toUser = (-transforms.GetWorldRotation(gridUid)).RotateVec(transforms.GetWorldPosition(user) - target.Position);
        if (Vector2.Dot(toUser, facing) <= 0 ||
            (Corner && Vector2.Dot(toUser, LeadShieldingComponent.RightOf(facing)) <= 0))
        {
            return false;
        }

        var hasWall = false;
        foreach (var anchored in maps.GetAnchoredEntities(gridUid, grid, tile))
        {
            if (entities.HasComponent<WallComponent>(anchored))
                hasWall = true;

            if (entities.TryGetComponent<LeadShieldingComponent>(anchored, out var shielding) &&
                shielding.Corner == Corner &&
                entities.GetComponent<TransformComponent>(anchored).LocalRotation.GetCardinalDir() == direction)
            {
                return false;
            }
        }

        return hasWall;
    }

    public ConstructionGuideEntry GenerateGuideEntry() => new()
    {
        Localization = "construction-step-condition-wallmount",
    };
}
