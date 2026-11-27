using System.Linq;
using Content.Server._Moonlight.Geyser;
using Content.Server._Moonlight.Station;
using Content.Server.Body.Components;
using Content.Server.Ghost.Roles.Components;
using Content.Server.NPC.HTN;
using Content.Shared._Moonlight.ZLevels.Core.Components;
using Content.Shared.Atmos.Components;
using Content.Shared.Atmos.Rotting;
using Content.Shared.Body.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
using Content.Shared.Damage.Components;
using Content.Shared.Interaction;
using Content.Shared.Mind.Components;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Movement.Pulling.Events;
using Content.Shared.NPC.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Sprite;
using Content.Shared.Tag;
using Content.Shared.Temperature.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Spawners;
using Robust.Shared.Utility;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace Content.Server.Parallax;

public sealed partial class BiomeSystem
{
    [Dependency] private ISerializationManager _moonlightSerialization = default!;
    [Dependency] private EntityQuery<MoonlightUndergroundBiomeComponent> _moonlightUndergroundQuery = default!;
    [Dependency] private EntityQuery<MoonlightBiomeAlwaysUnloadComponent> _moonlightAlwaysUnloadQuery = default!;
    [Dependency] private EntityQuery<MoonlightGeyserGeneratorComponent> _moonlightGeyserGeneratorQuery = default!;
    [Dependency] private EntityQuery<MoonlightGeyserOutletComponent> _moonlightGeyserOutletQuery = default!;
    [Dependency] private EntityQuery<MoonlightZPhysicsComponent> _moonlightZPhysicsQuery = default!;
    [Dependency] private EntityQuery<DamageableComponent> _moonlightDamageableQuery = default!;
    private readonly List<EntityUid> _moonlightBiomeSpawnedEntities = new();
    private readonly List<EntityUid> _moonlightMarkerTraversal = new();
    private readonly HashSet<EntityUid> _moonlightMarkerChildren = new();
    private readonly HashSet<string> _moonlightMarkerFactions = new();
    private readonly HashSet<string> _moonlightMarkerTags = new();
    private readonly HashSet<string> _moonlightMarkerSolutionContainers = new();
    private bool _moonlightBiomeSpawnTracking;
    private readonly Dictionary<(EntityPrototype Prototype, int Depth), MoonlightZPhysicsComponent> _moonlightZPhysicsDefaults = new();

    private void OnMoonlightBiomeEntityAdded(Entity<MetaDataComponent> entity)
    {
        if (_moonlightBiomeSpawnTracking)
            _moonlightBiomeSpawnedEntities.Add(entity);
    }

    private void OnMoonlightAmbientMarkerTouched(
        Entity<MoonlightBiomeAmbientMarkerComponent> entity,
        ref PullStartedMessage args)
    {
        entity.Comp.PlayerTouched = true;
    }

    private void OnMoonlightAmbientMarkerTouched(
        Entity<MoonlightBiomeAmbientMarkerComponent> entity,
        ref InteractHandEvent args)
    {
        entity.Comp.PlayerTouched = true;
    }

    private void OnMoonlightAmbientMarkerTouched(
        Entity<MoonlightBiomeAmbientMarkerComponent> entity,
        ref InteractUsingEvent args)
    {
        entity.Comp.PlayerTouched = true;
    }

    private static bool MoonlightMarkerUncomparableComponent(string name)
    {
        return name is "NpcFactionMember" or "MobState" or "Tag" or "Body" or "Internals" or
            "Actions" or "CustomLimbVisualizer" or "HealthExaminable" or "MovedByPressure" or
            "SolutionContainerManager";
    }

    private void CollectMoonlightMarkerChildren(EntityUid root, HashSet<EntityUid> children)
    {
        children.Clear();
        _moonlightMarkerTraversal.Clear();
        _moonlightMarkerTraversal.Add(root);
        for (var i = 0; i < _moonlightMarkerTraversal.Count; i++)
        {
            if (!_xformQuery.TryGetComponent(_moonlightMarkerTraversal[i], out var xform))
                continue;

            using var enumerator = xform.ChildEnumerator;
            while (enumerator.MoveNext(out var child))
            {
                if (children.Add(child))
                    _moonlightMarkerTraversal.Add(child);
            }
        }

        _moonlightMarkerTraversal.Clear();
    }

    private void CaptureMoonlightMarkerFactions(EntityUid root, HashSet<string> factions)
    {
        factions.Clear();
        if (!TryComp<NpcFactionMemberComponent>(root, out var member))
            return;

        foreach (var faction in member.Factions)
            factions.Add("member:" + faction);
        if (member.AddFriendlyFactions != null)
        {
            foreach (var faction in member.AddFriendlyFactions)
                factions.Add("friendly:" + faction);
        }

        if (member.AddHostileFactions != null)
        {
            foreach (var faction in member.AddHostileFactions)
                factions.Add("hostile:" + faction);
        }
    }

    private void CaptureMoonlightMarkerTags(EntityUid root, HashSet<string> tags)
    {
        tags.Clear();
        if (!TryComp<TagComponent>(root, out var component))
            return;

        foreach (var tag in component.Tags)
            tags.Add(tag.ToString());
    }

    private Dictionary<EntityUid, Vector2i>? SpawnMoonlightBiomeEntity(
        string prototype,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i tile,
        Dictionary<EntityUid, Vector2i>? loaded)
    {
        _moonlightBiomeSpawnedEntities.Clear();
        _moonlightBiomeSpawnTracking = true;
        EntityUid root;
        try
        {
            root = Spawn(prototype, _mapSystem.GridTileToLocal(gridUid, grid, tile));
        }
        catch
        {
            _moonlightBiomeSpawnedEntities.Clear();
            throw;
        }
        finally
        {
            _moonlightBiomeSpawnTracking = false;
        }

        if (!Deleted(root) && !EntityManager.IsQueuedForDeletion(root) &&
            _xformQuery.TryGetComponent(root, out var rootXform) &&
            rootXform.ParentUid == gridUid && !rootXform.Anchored)
        {
            _transform.AnchorEntity((root, rootXform), (gridUid, grid), tile);
        }

        foreach (var spawned in _moonlightBiomeSpawnedEntities)
        {
            if (Deleted(spawned) || EntityManager.IsQueuedForDeletion(spawned) ||
                !_xformQuery.TryGetComponent(spawned, out var xform) || xform.ParentUid != gridUid)
            {
                continue;
            }

            loaded ??= new Dictionary<EntityUid, Vector2i>(ChunkSize * ChunkSize);
            loaded.TryAdd(spawned, tile);
        }

        _moonlightBiomeSpawnedEntities.Clear();
        return loaded;
    }

    private Dictionary<EntityUid, Vector2i>? SpawnMoonlightBiomeMarkerEntity(
        string prototype,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i tile,
        Dictionary<EntityUid, Vector2i>? loaded,
        MoonlightBiomeMarkerCellState marker)
    {
        _moonlightBiomeSpawnedEntities.Clear();
        _moonlightBiomeSpawnTracking = true;
        EntityUid root;
        try
        {
            root = EntityManager.CreateEntityUninitialized(
                prototype,
                _mapSystem.GridTileToLocal(gridUid, grid, tile));
            RemComp<GhostTakeoverAvailableComponent>(root);
            RemComp<GhostRoleComponent>(root);
            EntityManager.InitializeAndStartEntity(root);
        }
        catch
        {
            _moonlightBiomeSpawnedEntities.Clear();
            throw;
        }
        finally
        {
            _moonlightBiomeSpawnTracking = false;
        }

        marker.Entities.Clear();
        marker.Root = root;
        foreach (var spawned in _moonlightBiomeSpawnedEntities)
        {
            if (Deleted(spawned) || EntityManager.IsQueuedForDeletion(spawned) ||
                !_xformQuery.TryGetComponent(spawned, out var xform) || xform.ParentUid != gridUid)
            {
                continue;
            }

            loaded ??= new Dictionary<EntityUid, Vector2i>(ChunkSize * ChunkSize);
            loaded.TryAdd(spawned, tile);
            marker.Entities.Add(spawned);
        }

        if (!Deleted(root) && !EntityManager.IsQueuedForDeletion(root) &&
            _xformQuery.TryGetComponent(root, out var markerXform) &&
            markerXform.ParentUid == gridUid && HasComp<HTNComponent>(root))
        {
            EnsureComp<MoonlightBiomeAmbientMarkerComponent>(root);
            var metadata = MetaData(root);
            marker.BaselineName = metadata.EntityName;
            marker.BaselineDescription = metadata.EntityDescription;
            var baseline = new Dictionary<string, IComponent>();
            var componentNames = new HashSet<string>();
            foreach (var component in AllComps(root))
            {
                if (component is MetaDataComponent or TransformComponent or MoonlightBiomeAmbientMarkerComponent)
                    continue;

                var name = EntityManager.ComponentFactory.GetRegistration(component.GetType()).Name;
                if (name == "ActiveNPC")
                    continue;
                componentNames.Add(name);
                if (component is HTNComponent or PhysicsComponent || MoonlightMarkerUncomparableComponent(name))
                    continue;
                baseline[name] = _moonlightSerialization.CreateCopy(component, notNullableOverride: true);
            }

            marker.BaselineComponents = baseline;
            marker.BaselineComponentNames = componentNames;
            var children = new HashSet<EntityUid>();
            CollectMoonlightMarkerChildren(root, children);
            marker.BaselineChildren = children;
            CaptureMoonlightMarkerFactions(root, _moonlightMarkerFactions);
            marker.BaselineFactions = new HashSet<string>(_moonlightMarkerFactions);
            CaptureMoonlightMarkerTags(root, _moonlightMarkerTags);
            marker.BaselineTags = new HashSet<string>(_moonlightMarkerTags);
            marker.BaselineSolutionContainers = TryComp<SolutionContainerManagerComponent>(root, out var solutions)
                ? new HashSet<string>(solutions.Containers)
                : new HashSet<string>();
        }

        _moonlightBiomeSpawnedEntities.Clear();
        return loaded;
    }

    private bool MoonlightBiomeLoadsEntities(EntityUid gridUid)
    {
        return !_moonlightUndergroundQuery.TryComp(gridUid, out var underground) || underground.LoadEntities;
    }

    private bool MoonlightBiomeLoadsDecals(EntityUid gridUid)
    {
        return !_moonlightUndergroundQuery.TryComp(gridUid, out var underground) || underground.LoadDecals;
    }

    private int MoonlightBiomeDepth(EntityUid gridUid)
    {
        return _moonlightZMapQuery.TryComp(Transform(gridUid).MapUid, out var zMap) ? zMap.Depth : 0;
    }

    private bool MoonlightHasBlockingAnchoredEntity(
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i tile)
    {
        var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, tile);
        while (anchored.MoveNext(out var entity))
        {
            if (Deleted(entity.Value) || EntityManager.IsQueuedForDeletion(entity.Value) ||
                HasComp<TimedDespawnComponent>(entity.Value))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private bool MoonlightCanUnloadTrackedBiomeEntity(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i tile,
        EntityUid uid,
        int depth)
    {
        var metadata = MetaData(uid);
        var rootAnchor = metadata.EntityPrototype is { } prototype &&
                         prototype.Components.TryGetValue("Transform", out var transformEntry) &&
                         transformEntry.Component is TransformComponent prototypeTransform &&
                         !prototypeTransform.Anchored && Transform(uid).Anchored &&
                         TryGetEntity(tile, biome, (gridUid, grid), out var rootPrototype) &&
                         prototype.ID == rootPrototype;
        return MoonlightCanUnloadBiomeEntity(gridUid, uid, depth, rootAnchor);
    }

    private bool MoonlightCanUnloadMarkerEntity(
        MoonlightBiomeMarkerCellState marker,
        EntityUid gridUid,
        EntityUid uid,
        int depth)
    {
        if (marker.Root != uid || marker.BaselineComponents == null)
            return MoonlightCanUnloadBiomeEntity(gridUid, uid, depth, strippedGhostRole: uid == marker.Root);

        if (marker.BaselineComponentNames == null || marker.BaselineChildren == null ||
            marker.BaselineFactions == null || marker.BaselineTags == null ||
            marker.BaselineSolutionContainers == null)
        {
            return false;
        }

        if (!TryComp<MoonlightBiomeAmbientMarkerComponent>(uid, out var ambient) || ambient.PlayerTouched ||
            HasComp<ActorComponent>(uid) ||
            TryComp<MindContainerComponent>(uid, out var mind) && (mind.HasMind || mind.Mind != null) ||
            _moonlightDamageableQuery.TryComp(uid, out var damageable) && damageable.TotalDamage != 0 ||
            TryComp<MobStateComponent>(uid, out var mobState) && mobState.CurrentState != MobState.Alive)
        {
            return false;
        }

        var metadata = MetaData(uid);
        if (metadata.EntityPrototype?.ID != marker.Prototype ||
            metadata.EntityName != marker.BaselineName ||
            metadata.EntityDescription != marker.BaselineDescription)
        {
            return false;
        }

        CollectMoonlightMarkerChildren(uid, _moonlightMarkerChildren);
        if (!_moonlightMarkerChildren.SetEquals(marker.BaselineChildren))
            return false;
        CaptureMoonlightMarkerFactions(uid, _moonlightMarkerFactions);
        if (!_moonlightMarkerFactions.SetEquals(marker.BaselineFactions))
            return false;
        CaptureMoonlightMarkerTags(uid, _moonlightMarkerTags);
        if (!_moonlightMarkerTags.SetEquals(marker.BaselineTags))
            return false;
        _moonlightMarkerSolutionContainers.Clear();
        if (TryComp<SolutionContainerManagerComponent>(uid, out var solutions))
        {
            _moonlightMarkerSolutionContainers.UnionWith(solutions.Containers);
            if (solutions.Solutions != null)
                return false;
        }
        if (!_moonlightMarkerSolutionContainers.SetEquals(marker.BaselineSolutionContainers))
            return false;

        var baseline = marker.BaselineComponents;
        var componentNames = marker.BaselineComponentNames;
        var remaining = componentNames.Count;
        foreach (var component in AllComps(uid))
        {
            if (component.Deleted)
                return false;
            if (component is MetaDataComponent or TransformComponent or MoonlightBiomeAmbientMarkerComponent)
                continue;

            var type = component.GetType();
            var name = EntityManager.ComponentFactory.GetRegistration(type).Name;
            if (name == "ActiveNPC")
                continue;
            if (!componentNames.Contains(name))
                return false;

            remaining--;
            if (!baseline.TryGetValue(name, out var expected))
                continue;
            if (component is TemperatureComponent temperature && expected is TemperatureComponent initialTemperature)
            {
                if (TryComp<TemperatureDamageComponent>(uid, out var temperatureDamage) &&
                    (temperature.CurrentTemperature < temperatureDamage.ColdDamageThreshold ||
                     temperature.CurrentTemperature > temperatureDamage.HeatDamageThreshold))
                    return false;

                initialTemperature.CurrentTemperature = temperature.CurrentTemperature;
            }
            else if (component is TemperatureDamageComponent temperatureDamage &&
                     expected is TemperatureDamageComponent initialTemperatureDamage)
            {
                if (temperatureDamage.TakingDamage)
                    return false;

                initialTemperatureDamage.LastUpdate = temperatureDamage.LastUpdate;
            }
            else if (component is FlammableComponent flammable && expected is FlammableComponent initialFlammable)
            {
                initialFlammable.NextUpdate = flammable.NextUpdate;
            }
            else if (component is PerishableComponent perishable &&
                     (perishable.RotAccumulator != TimeSpan.Zero || perishable.Stage != 0 || perishable.ForceRotProgression))
            {
                return false;
            }

            MoonlightSynchronizeMarkerSnapshotClocks(component, expected);
            if (!_moonlightSerialization.DataFieldEquals(type, component, expected))
                return false;
        }

        return remaining == 0;
    }

#pragma warning disable RA0002
    private static void MoonlightSynchronizeMarkerSnapshotClocks(IComponent component, IComponent snapshot)
    {
        switch (component, snapshot)
        {
            case (ThermalRegulatorComponent current, ThermalRegulatorComponent baseline):
                baseline.NextUpdate = current.NextUpdate;
                break;
            case (BloodstreamComponent current, BloodstreamComponent baseline):
                baseline.NextUpdate = current.NextUpdate;
                break;
            case (PerishableComponent current, PerishableComponent baseline):
                baseline.RotNextUpdate = current.RotNextUpdate;
                break;
        }
    }
#pragma warning restore RA0002

    private bool MoonlightCanUnloadBiomeEntity(
        EntityUid gridUid,
        EntityUid uid,
        int depth,
        bool rootAnchor = false,
        bool strippedGhostRole = false)
    {
        if (_moonlightAlwaysUnloadQuery.HasComponent(uid))
            return true;

        if (!_moonlightStreamingQuery.HasComp(gridUid))
            return EntityManager.IsDefault(uid);

        if (_moonlightDamageableQuery.TryComp(uid, out var damageable) && damageable.TotalDamage != 0)
            return false;

        var metadata = MetaData(uid);
        if (metadata.EntityPrototype is not { } prototype ||
            metadata.EntityName != prototype.Name || metadata.EntityDescription != prototype.Description)
            return false;

        if (prototype.Components.TryGetValue("Transform", out var transformEntry) &&
            transformEntry.Component is TransformComponent prototypeTransform &&
            Transform(uid).Anchored != prototypeTransform.Anchored &&
            !(rootAnchor && Transform(uid).Anchored && !prototypeTransform.Anchored))
        {
            return false;
        }

        var remaining = prototype.Components.Count;
        if (prototype.Components.ContainsKey("Transform"))
            remaining--;
        if (prototype.Components.ContainsKey("MetaData"))
            remaining--;
        if (strippedGhostRole && prototype.Components.ContainsKey("GhostRole"))
            remaining--;
        if (strippedGhostRole && prototype.Components.ContainsKey("GhostTakeoverAvailable"))
            remaining--;

        foreach (var component in AllComps(uid))
        {
            if (component.Deleted)
                return false;
            if (component is TransformComponent or MetaDataComponent)
                continue;

            var type = component.GetType();
            var name = EntityManager.ComponentFactory.GetRegistration(type).Name;
            if (!prototype.Components.TryGetValue(name, out var entry))
                return false;
            remaining--;

            if (component is TagComponent tags && entry.Component is TagComponent prototypeTags)
            {
                if (tags.Tags.Count != prototypeTags.Tags.Count || !_tags.HasAllTags(tags, prototypeTags.Tags))
                    return false;
                continue;
            }

            if (component is Content.Server.Gatherable.Components.GatherableComponent gatherable &&
                entry.Component is Content.Server.Gatherable.Components.GatherableComponent prototypeGatherable)
            {
                if (gatherable.GatherOffset != prototypeGatherable.GatherOffset ||
                    !_moonlightSerialization.DataFieldEquals(gatherable.ToolWhitelist, prototypeGatherable.ToolWhitelist) ||
                    !_moonlightSerialization.DataFieldEquals(gatherable.Loot, prototypeGatherable.Loot) ||
                    !_moonlightSerialization.DataFieldEquals(gatherable.ToolQualities, prototypeGatherable.ToolQualities))
                {
                    return false;
                }

                continue;
            }

            if (component is RandomSpriteComponent randomSprite &&
                entry.Component is RandomSpriteComponent prototypeRandomSprite)
            {
                if (randomSprite.GetAllGroups != prototypeRandomSprite.GetAllGroups ||
                    !_moonlightSerialization.DataFieldEquals(randomSprite.Available, prototypeRandomSprite.Available) ||
                    !_moonlightSerialization.DataFieldEquals(randomSprite.HeldPrefixes, prototypeRandomSprite.HeldPrefixes) ||
                    prototypeRandomSprite.Selected.Count > 0 &&
                    !_moonlightSerialization.DataFieldEquals(randomSprite.Selected, prototypeRandomSprite.Selected))
                {
                    return false;
                }

                continue;
            }

            var expected = entry.Component;
            if (component is MoonlightZPhysicsComponent && expected is MoonlightZPhysicsComponent prototypePhysics)
            {
                var key = (prototype, depth);
                if (!_moonlightZPhysicsDefaults.TryGetValue(key, out var physics))
                {
                    physics = _moonlightSerialization.CreateCopy(prototypePhysics, notNullableOverride: true);
                    physics.CurrentZLevel = depth;
                    _moonlightZPhysicsDefaults[key] = physics;
                }
                expected = physics;
            }

            if (!_moonlightSerialization.DataFieldEquals(type, component, expected))
                return false;
        }

        return remaining == 0;
    }

    private bool MoonlightCanUnloadBiomeEntity(EntityUid gridUid, EntityUid uid)
    {
        return MoonlightCanUnloadBiomeEntity(gridUid, uid, MoonlightBiomeDepth(gridUid));
    }

    private bool MoonlightHasPersistentBiomeDependent(
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i tile,
        EntityUid biomeEntity)
    {
        if (!_moonlightGeyserOutletQuery.HasComp(biomeEntity))
            return false;

        var anchored = _mapSystem.GetAnchoredEntitiesEnumerator(gridUid, grid, tile);
        while (anchored.MoveNext(out var other))
        {
            if (other.Value != biomeEntity && _moonlightGeyserGeneratorQuery.HasComp(other.Value))
                return true;
        }

        return false;
    }

    private Dictionary<Vector2i, EntityUid> GetMoonlightReplaceableMarkerEntities(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Box2i bounds)
    {
        var result = new Dictionary<Vector2i, EntityUid>();
        var depth = MoonlightBiomeDepth(gridUid);
        foreach (var loaded in biome.LoadedEntities.Values)
        {
            foreach (var (entity, tile) in loaded)
            {
                if (!bounds.Contains(tile) || Deleted(entity) ||
                    !_xformQuery.TryGetComponent(entity, out var xform) || !xform.Anchored ||
                    _mapSystem.LocalToTile(gridUid, grid, xform.Coordinates) != tile ||
                    MoonlightHasPersistentBiomeDependent(gridUid, grid, tile, entity) ||
                    !MoonlightCanUnloadBiomeEntity(gridUid, entity, depth))
                {
                    continue;
                }

                result.TryAdd(tile, entity);
            }
        }

        return result;
    }

    private bool TryRemoveMoonlightMarkerBaseline(
        BiomeComponent biome,
        EntityUid gridUid,
        MapGridComponent grid,
        Vector2i chunk,
        Vector2i node)
    {
        if (!biome.LoadedEntities.TryGetValue(chunk, out var loaded))
            return true;

        _moonlightUnloadEntities.Clear();
        foreach (var (entity, tile) in loaded)
        {
            if (tile != node)
                continue;
            _moonlightUnloadEntities.Add((entity, tile));
        }

        if (_moonlightUnloadEntities.Count == 0)
            return true;

        var depth = MoonlightBiomeDepth(gridUid);
        foreach (var (baseline, _) in _moonlightUnloadEntities)
        {
            if (Deleted(baseline) || !_xformQuery.TryGetComponent(baseline, out var xform) ||
                _mapSystem.LocalToTile(gridUid, grid, xform.Coordinates) != node ||
                MoonlightHasPersistentBiomeDependent(gridUid, grid, node, baseline) ||
                !MoonlightCanUnloadTrackedBiomeEntity(biome, gridUid, grid, node, baseline, depth))
            {
                return false;
            }
        }

        foreach (var (baseline, _) in _moonlightUnloadEntities)
        {
            Del(baseline);
            loaded.Remove(baseline);
        }

        if (loaded.Count == 0)
            biome.LoadedEntities.Remove(chunk);
        return true;
    }
}
