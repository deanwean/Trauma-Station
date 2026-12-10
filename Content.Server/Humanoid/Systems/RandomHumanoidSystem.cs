using System.Linq;
using Content.Server.Ghost.Roles.Components;
using Content.Server.Humanoid.Components;
using Content.Server.RandomMetadata;
using Content.Shared.Body;
using Content.Shared.Clothing;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Humanoid;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Roles;
using Content.Shared.Station.Systems;
using Content.Trauma.Common.Inventory;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Serialization.Manager;

namespace Content.Server.Humanoid.Systems;

/// <summary>
///     This deals with spawning and setting up random humanoids.
/// </summary>
public sealed partial class RandomHumanoidSystem : EntitySystem
{
    [Dependency] private HumanoidProfileSystem _humanoidProfile = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private MetaDataSystem _metaData = default!;
    [Dependency] private SharedVisualBodySystem _visualBody = default!;
    [Dependency] private StationSpawningSystem _stationSpawning = default!;
    [Dependency] private IRobustRandom _random = default!;

    private const float VisitorCosmeticChance = 0.25f;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<RandomHumanoidSpawnerComponent, MapInitEvent>(OnMapInit,
            after: new []{ typeof(RandomMetadataSystem) });
    }

    private void OnMapInit(EntityUid uid, RandomHumanoidSpawnerComponent component, MapInitEvent args)
    {
        QueueDel(uid);
        if (component.SettingsPrototypeId != null)
            SpawnRandomHumanoid(component.SettingsPrototypeId, Transform(uid).Coordinates, MetaData(uid).EntityName);
    }

    public EntityUid SpawnRandomHumanoid(string prototypeId, EntityCoordinates coordinates, string name)
    {
        if (!ProtoMan.TryIndex<RandomHumanoidSettingsPrototype>(prototypeId, out var prototype))
            throw new ArgumentException("Could not get random humanoid settings");

        // <Trauma> - use whitelist instead if it's defined
        var profile = prototype.SpeciesWhitelist != null
            ? HumanoidCharacterProfile.RandomWithSpecies(prototype.SpeciesWhitelist)
            : HumanoidCharacterProfile.Random(prototype.SpeciesBlacklist);
        // </Trauma>
        if (!prototype.RandomizeBodyMarkings)
        {
            foreach (var markings in profile.Appearance.Markings.Values)
            {
                foreach (var layer in markings.Keys.ToArray())
                {
                    if (layer is not (HumanoidVisualLayers.Hair or HumanoidVisualLayers.FacialHair))
                        markings.Remove(layer);
                }
            }
        }

        var speciesProto = ProtoMan.Index<SpeciesPrototype>(profile.Species);
        var humanoid = EntityManager.CreateEntityUninitialized(speciesProto.Prototype, coordinates);

        _metaData.SetEntityName(humanoid, prototype.RandomizeName ? profile.Name : name);

        // <Trauma> - replace null check + dogshit with AddComponents
        EntityManager.AddComponents(humanoid, prototype.Components);
        // </Trauma>

        // The filtered profile is applied below. Skip the independent appearance roll at map init.
        if (!prototype.RandomizeBodyMarkings)
            RemComp<RandomHumanoidAppearanceComponent>(humanoid);

        EntityManager.InitializeAndStartEntity(humanoid);

        // Some visitor archetypes have no corresponding station job and still use their own gear.
        if (prototype.UseJobLoadout &&
            TryComp<GhostRoleComponent>(humanoid, out var ghostRole) &&
            ghostRole.JobProto is { } jobId &&
            ProtoMan.Resolve(jobId, out var job) &&
            job.JobEntity == null)
        {
            if (!prototype.RandomizeName)
                profile = profile.WithName(MetaData(humanoid).EntityName);

            PrepareVisitorLoadout(job, profile);
            return _stationSpawning.SpawnPlayerMob(coordinates, jobId, profile, station: null, entity: humanoid);
        }

        _visualBody.ApplyProfileTo(humanoid, profile);
        _humanoidProfile.ApplyProfileTo(humanoid, profile);

        return humanoid;
    }

    private void PrepareVisitorLoadout(JobPrototype job, HumanoidCharacterProfile profile)
    {
        var loadoutId = LoadoutSystem.GetJobPrototype(job.ID);
        if (!ProtoMan.TryIndex(loadoutId, out RoleLoadoutPrototype? role))
            return;

        var loadout = new RoleLoadout(loadoutId);
        loadout.SetDefault(profile, null, ProtoMan, force: true);
        ProtoMan.Resolve(job.StartingGear, out var startingGear);

        foreach (var (groupId, selected) in loadout.SelectedLoadouts)
        {
            var group = ProtoMan.Index(groupId);
            if (group.Hidden || group.MaxLimit != 1 || selected.Count > 1)
                continue;

            ProtoId<InventorySlotPrototype>? selectedSlot = null;
            if (selected.Count == 1)
            {
                selectedSlot = GetCosmeticSlot(ProtoMan.Index(selected[0].Prototype));
                if (selectedSlot == null)
                    continue;
            }

            if (!_random.Prob(VisitorCosmeticChance))
                continue;

            var alternatives = new List<ProtoId<LoadoutPrototype>>();
            foreach (var option in group.Loadouts)
            {
                var slot = GetCosmeticSlot(ProtoMan.Index(option));
                if (slot is not { } cosmeticSlot ||
                    (selectedSlot != null && cosmeticSlot != selectedSlot.Value) ||
                    startingGear?.Equipment.ContainsKey(cosmeticSlot) == true ||
                    (selected.Count == 1 && option == selected[0].Prototype))
                    continue;

                alternatives.Add(option);
            }

            if (alternatives.Count == 0)
                continue;

            selected.Clear();
            loadout.AddLoadout(groupId, _random.Pick(alternatives), ProtoMan);
        }

        profile.SetLoadout(loadout);
    }

    private static ProtoId<InventorySlotPrototype>? GetCosmeticSlot(LoadoutPrototype loadout)
    {
        if (loadout.StartingGear != null || loadout.Effects.Count != 0 ||
            loadout.Equipment.Count != 1 || loadout.Inhand.Count != 0 || loadout.Storage.Count != 0)
            return null;

        var slot = loadout.Equipment.Keys.Single();
        return slot.Id is "head" or "neck" or "outerClothing" ? (ProtoId<InventorySlotPrototype>?) slot : null;
    }
}
