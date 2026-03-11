using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.NPC.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Tag;
using Content.Shared.VendingMachines;
using Robust.Shared.Map;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Botany;

// ── Seed Operators ──────────────────────────────────────────────

/// <summary>
/// Dispenses a seed from a target vending machine into the NPC's hand.
/// When OrderBased is true, vends the specific seed for the first Pending order.
/// Otherwise vends a random seed.
/// </summary>
public sealed partial class VendSeedOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    [Dependency] private readonly IRobustRandom _random = default!;

    private SharedVendingMachineSystem _vendingSystem = default!;
    private SharedHandsSystem _handsSystem = default!;

    [DataField("targetKey")]
    public string TargetKey = "Target";

    [DataField]
    public bool OrderBased;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _vendingSystem = sysManager.GetEntitySystem<SharedVendingMachineSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        blackboard.Remove<EntityUid>(TargetKey);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>(TargetKey, out var vendor, _entMan) || _entMan.Deleted(vendor))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<VendingMachineComponent>(vendor, out var vendComp))
            return HTNOperatorStatus.Failed;

        var available = _vendingSystem.GetAvailableInventory(vendor, vendComp);
        if (available.Count == 0)
            return HTNOperatorStatus.Failed;

        VendingMachineInventoryEntry? entry = null;

        if (OrderBased)
        {
            if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var convComp))
                return HTNOperatorStatus.Failed;

            var pendingOrder = convComp.Orders.FirstOrDefault(o => o.Status == OrderStatus.Pending);
            if (pendingOrder == null)
                return HTNOperatorStatus.Failed;

            foreach (var e in available)
            {
                if (e.ID == pendingOrder.PacketPrototype)
                {
                    entry = e;
                    break;
                }
            }

            if (entry == null)
                return HTNOperatorStatus.Failed;
        }
        else
        {
            entry = _random.Pick(available);
        }

        var xform = _entMan.GetComponent<TransformComponent>(vendor);
        var seed = _entMan.SpawnEntity(entry.ID, xform.Coordinates);

        if (!_handsSystem.TryPickupAnyHand(owner, seed, checkActionBlocker: false, animate: false))
        {
            _entMan.DeleteEntity(seed);
            return HTNOperatorStatus.Failed;
        }

        entry.Amount--;

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Gets a seed packet (entity with SeedComponent) from the NPC's backpack into their hand.
/// Stows the current hand item first if needed.
/// </summary>
public sealed partial class PickUpSeedOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;
    private InventorySystem _inventorySystem = default!;
    private SharedStorageSystem _storageSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
        _storageSystem = sysManager.GetEntitySystem<SharedStorageSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (_handsSystem.TryGetActiveItem(owner, out var activeItem) &&
            _entMan.HasComponent<SeedComponent>(activeItem.Value))
        {
            return HTNOperatorStatus.Finished;
        }

        if (!_inventorySystem.TryGetSlotEntity(owner, "back", out var backpack) ||
            !_entMan.TryGetComponent<StorageComponent>(backpack, out var storageComp))
        {
            return HTNOperatorStatus.Failed;
        }

        if (activeItem != null)
        {
            if (!_storageSystem.Insert(backpack.Value, activeItem.Value, out _, owner, storageComp, playSound: false))
                return HTNOperatorStatus.Failed;
        }

        EntityUid? seed = null;
        foreach (var item in storageComp.Container.ContainedEntities)
        {
            if (_entMan.HasComponent<SeedComponent>(item))
            {
                seed = item;
                break;
            }
        }

        if (seed == null)
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryPickupAnyHand(owner, seed.Value, checkActionBlocker: false, animate: false))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// After planting a seed, links the Target tray to the first Pending order
/// and transitions its status to Growing.
/// </summary>
public sealed partial class AssignTrayToOrderOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var tray, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        foreach (var order in conv.Orders)
        {
            if (order.Status != OrderStatus.Pending)
                continue;

            order.TrayEntity = tray;
            order.Status = OrderStatus.Growing;

            // Instant growth for NPC requesters (e.g., chef NPC).
            // If the requester has an HTNComponent, set plant age to maturation so it's harvest-ready.
            if (_entMan.HasComponent<HTNComponent>(order.Requester) &&
                _entMan.TryGetComponent<PlantHolderComponent>(tray, out var ph) &&
                ph.Seed != null)
            {
                ph.Age = (int) ph.Seed.Maturation;
            }

            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }
}

// ── Harvest / Tool Operators ────────────────────────────────────

/// <summary>
/// Gets a tool from the NPC's backpack by tag, or stows the current hand item back into the backpack.
/// </summary>
public sealed partial class PickUpToolOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;
    private InventorySystem _inventorySystem = default!;
    private SharedStorageSystem _storageSystem = default!;
    private TagSystem _tagSystem = default!;

    [DataField]
    public string Tag = string.Empty;

    [DataField]
    public bool Stow;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
        _storageSystem = sysManager.GetEntitySystem<SharedStorageSystem>();
        _tagSystem = sysManager.GetEntitySystem<TagSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_inventorySystem.TryGetSlotEntity(owner, "back", out var backpack) ||
            !_entMan.TryGetComponent<StorageComponent>(backpack, out var storageComp))
        {
            return HTNOperatorStatus.Failed;
        }

        return Stow
            ? StowItem(owner, backpack.Value, storageComp)
            : GetTool(owner, backpack.Value, storageComp);
    }

    private HTNOperatorStatus GetTool(EntityUid owner, EntityUid backpack, StorageComponent storageComp)
    {
        if (string.IsNullOrEmpty(Tag))
            return HTNOperatorStatus.Failed;

        if (_handsSystem.TryGetActiveItem(owner, out var activeItem) &&
            _tagSystem.HasTag(activeItem.Value, Tag))
        {
            return HTNOperatorStatus.Finished;
        }

        if (activeItem != null)
        {
            if (!_storageSystem.Insert(backpack, activeItem.Value, out _, owner, storageComp, playSound: false))
                return HTNOperatorStatus.Failed;
        }

        EntityUid? targetItem = null;
        foreach (var item in storageComp.Container.ContainedEntities)
        {
            if (_tagSystem.HasTag(item, Tag))
            {
                targetItem = item;
                break;
            }
        }

        if (targetItem == null)
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryPickupAnyHand(owner, targetItem.Value, checkActionBlocker: false, animate: false))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }

    private HTNOperatorStatus StowItem(EntityUid owner, EntityUid backpack, StorageComponent storageComp)
    {
        if (!_handsSystem.TryGetActiveItem(owner, out var activeItem))
            return HTNOperatorStatus.Finished;

        if (!_storageSystem.Insert(backpack, activeItem.Value, out _, owner, storageComp, playSound: false))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Finds all nearby ProduceComponent entities and inserts them into the NPC's plant bag (StorageComponent).
/// Checks hands first, then belt slot.
/// </summary>
public sealed partial class CollectProduceInBagOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedHandsSystem _handsSystem = default!;
    private SharedStorageSystem _storageSystem = default!;
    private InventorySystem _inventorySystem = default!;

    [DataField]
    public float Range = 2f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _storageSystem = sysManager.GetEntitySystem<SharedStorageSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        EntityUid bag = default;
        StorageComponent? storageComp = null;

        foreach (var handId in _handsSystem.EnumerateHands(owner))
        {
            var held = _handsSystem.GetHeldItem(owner, handId);
            if (held is { } heldEnt &&
                _entMan.TryGetComponent<StorageComponent>(heldEnt, out storageComp))
            {
                bag = heldEnt;
                break;
            }
        }

        if (bag == default &&
            _inventorySystem.TryGetSlotEntity(owner, "belt", out var beltItem) &&
            _entMan.TryGetComponent<StorageComponent>(beltItem, out storageComp))
        {
            bag = beltItem.Value;
        }

        if (bag == default || storageComp == null)
            return HTNOperatorStatus.Failed;

        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var produces = _lookup.GetEntitiesInRange<ProduceComponent>(ownerXform.Coordinates, Range);

        if (produces.Count == 0)
            return HTNOperatorStatus.Failed;

        // Build lookup of plant name → requester from ALL Harvested orders.
        // Also try tray-based matching: if blackboard has a Target tray, prefer the order that owns that tray.
        EntityUid? trayRequester = null;
        var plantToRequester = new Dictionary<string, EntityUid>(StringComparer.OrdinalIgnoreCase);

        if (_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
        {
            // Check if we can match by tray (most precise)
            if (blackboard.TryGetValue<EntityUid>("Target", out var targetTray, _entMan))
            {
                foreach (var order in conv.Orders)
                {
                    if (order.Status == OrderStatus.Harvested && order.TrayEntity == targetTray)
                    {
                        trayRequester = order.Requester;
                        break;
                    }
                }
            }

            // Build plant name → requester map from all Harvested orders
            foreach (var order in conv.Orders)
            {
                if (order.Status == OrderStatus.Harvested && !plantToRequester.ContainsKey(order.PlantName))
                    plantToRequester[order.PlantName] = order.Requester;
            }
        }

        var inserted = false;
        foreach (var produce in produces)
        {
            if (_storageSystem.Insert(bag, produce, out _, null, storageComp, playSound: false))
            {
                inserted = true;

                // Determine the correct owner for this produce:
                // 1. Tray-based match (most precise)
                // 2. Plant name match (fallback)
                EntityUid? matchedRequester = trayRequester;

                if (matchedRequester == null &&
                    _entMan.TryGetComponent<ProduceComponent>(produce, out var prodComp) &&
                    prodComp.Seed != null)
                {
                    plantToRequester.TryGetValue(prodComp.Seed.DisplayName, out var byName);
                    if (byName != default)
                        matchedRequester = byName;
                }

                if (matchedRequester != null)
                {
                    var ownerComp = _entMan.EnsureComponent<ProduceOwnerComponent>(produce);
                    ownerComp.Owner = matchedRequester.Value;
                }
            }
        }

        return inserted ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
    }
}

/// <summary>
/// Finds the nearest ProduceComponent entity within range and picks it up.
/// </summary>
public sealed partial class PickUpNearbyProduceOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedHandsSystem _handsSystem = default!;

    [DataField]
    public float Range = 2f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        var produces = _lookup.GetEntitiesInRange<ProduceComponent>(ownerXform.Coordinates, Range);

        if (produces.Count == 0)
            return HTNOperatorStatus.Failed;

        EntityUid bestProduce = default;
        var bestDist = float.MaxValue;

        foreach (var produce in produces)
        {
            var produceXform = _entMan.GetComponent<TransformComponent>(produce);
            var dist = (ownerPos - _xformSystem.GetWorldPosition(produceXform)).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                bestProduce = produce;
            }
        }

        if (bestProduce == default)
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryPickupAnyHand(owner, bestProduce, checkActionBlocker: false, animate: false))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Finds a tray associated with an active order that matches the given criteria
/// and sets Target + TargetCoordinates on the blackboard.
/// Only selects trays within range of a BotanyZoneMarker (if any markers exist).
/// </summary>
public sealed partial class SelectOrderTrayOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;

    [DataField]
    public OrderTrayFilter Filter = OrderTrayFilter.Any;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var convComp))
            return (false, null);

        foreach (var order in convComp.Orders)
        {
            if (order.TrayEntity == null || !_entMan.EntityExists(order.TrayEntity.Value))
                continue;

            if (!_entMan.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph))
                continue;

            var matches = Filter switch
            {
                OrderTrayFilter.NeedsWater => order.Status == OrderStatus.Growing && ph.WaterLevel <= 70f && ph.Seed != null,
                OrderTrayFilter.NeedsWeeding => order.Status == OrderStatus.Growing && ph.WeedLevel >= 2f && ph.Seed != null,
                OrderTrayFilter.HarvestReady => order.Status is OrderStatus.Growing or OrderStatus.ReadyToHarvest && ph.Harvest,
                OrderTrayFilter.Dead => order.Status == OrderStatus.Growing && ph.Dead && ph.Seed != null,
                OrderTrayFilter.NeedsTending => order.Status == OrderStatus.TendingRequested && ph.Seed != null && !ph.Dead && !ph.Harvest,
                _ => true,
            };

            if (!matches)
                continue;

            // Eagerly promote Growing → ReadyToHarvest to prevent race with cleanup system.
            // Without this, MarkOrderStatusOperator(from: ReadyToHarvest) can fail if the
            // HTN replans before the cleanup system promotes the status.
            if (Filter == OrderTrayFilter.HarvestReady && order.Status == OrderStatus.Growing)
                order.Status = OrderStatus.ReadyToHarvest;

            if (!IsInBotanyZone(order.TrayEntity.Value))
                continue;

            var trayXform = _entMan.GetComponent<TransformComponent>(order.TrayEntity.Value);
            return (true, new Dictionary<string, object>
            {
                { "Target", order.TrayEntity.Value },
                { "TargetCoordinates", trayXform.Coordinates },
            });
        }

        return (false, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var convComp))
            return HTNOperatorStatus.Failed;

        foreach (var order in convComp.Orders)
        {
            if (order.TrayEntity == null || !_entMan.EntityExists(order.TrayEntity.Value))
                continue;

            if (!_entMan.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph))
                continue;

            var matches = Filter switch
            {
                OrderTrayFilter.NeedsWater => order.Status == OrderStatus.Growing && ph.WaterLevel <= 70f && ph.Seed != null,
                OrderTrayFilter.NeedsWeeding => order.Status == OrderStatus.Growing && ph.WeedLevel >= 2f && ph.Seed != null,
                OrderTrayFilter.HarvestReady => order.Status is OrderStatus.Growing or OrderStatus.ReadyToHarvest && ph.Harvest,
                OrderTrayFilter.Dead => order.Status == OrderStatus.Growing && ph.Dead && ph.Seed != null,
                OrderTrayFilter.NeedsTending => order.Status == OrderStatus.TendingRequested && ph.Seed != null && !ph.Dead && !ph.Harvest,
                _ => true,
            };

            if (!matches)
                continue;

            // Eagerly promote Growing → ReadyToHarvest to prevent race with cleanup system.
            // Without this, MarkOrderStatusOperator(from: ReadyToHarvest) can fail if the
            // HTN replans before the cleanup system promotes the status.
            if (Filter == OrderTrayFilter.HarvestReady && order.Status == OrderStatus.Growing)
                order.Status = OrderStatus.ReadyToHarvest;

            if (!IsInBotanyZone(order.TrayEntity.Value))
                continue;

            var trayXform = _entMan.GetComponent<TransformComponent>(order.TrayEntity.Value);
            blackboard.SetValue("Target", order.TrayEntity.Value);
            blackboard.SetValue("TargetCoordinates", trayXform.Coordinates);
            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }

    private bool IsInBotanyZone(EntityUid entity)
    {
        var entityXform = _entMan.GetComponent<TransformComponent>(entity);
        var entityPos = _xformSystem.GetWorldPosition(entityXform);

        var hasAnyMarker = false;
        var markers = _entMan.EntityQueryEnumerator<BotanyZoneMarkerComponent, TransformComponent>();

        while (markers.MoveNext(out _, out var marker, out var markerXform))
        {
            hasAnyMarker = true;
            var markerPos = _xformSystem.GetWorldPosition(markerXform);
            var dist = (entityPos - markerPos).LengthSquared();

            if (dist <= marker.Radius * marker.Radius)
                return true;
        }

        return !hasAnyMarker;
    }
}

public enum OrderTrayFilter
{
    Any,
    NeedsWater,
    NeedsWeeding,
    HarvestReady,
    Dead,
    NeedsTending
}

/// <summary>
/// Applies a growth boost to the targeted plant tray via AffectGrowth,
/// sets a per-tray cooldown, and resets the order status back to Growing.
/// </summary>
public sealed partial class TendGrowthOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    [Dependency] private readonly IGameTiming _timing = default!;

    private PlantHolderSystem _plantHolder = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _plantHolder = sysManager.GetEntitySystem<PlantHolderSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var tray, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<PlantHolderComponent>(tray, out var ph))
            return HTNOperatorStatus.Failed;

        if (ph.Seed == null || ph.Dead || ph.Harvest)
            return HTNOperatorStatus.Failed;

        _plantHolder.AffectGrowth(tray, conv.TendGrowthAmount, ph);

        conv.TrayTendCooldowns[tray] = _timing.CurTime + TimeSpan.FromSeconds(conv.TendCooldownSeconds);

        foreach (var order in conv.Orders)
        {
            if (order.TrayEntity == tray && order.Status == OrderStatus.TendingRequested)
            {
                order.Status = OrderStatus.Growing;
                break;
            }
        }

        return HTNOperatorStatus.Finished;
    }
}
