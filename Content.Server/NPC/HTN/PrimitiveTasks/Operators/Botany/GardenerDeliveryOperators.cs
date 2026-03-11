using System.Threading;
using System.Threading.Tasks;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.NPC.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.SmartFridge;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.Map;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Botany;

// ── Storage Operators ───────────────────────────────────────────

/// <summary>
/// Finds the nearest SmartFridge and sets Target + TargetCoordinates on the blackboard.
/// </summary>
public sealed partial class SelectNearbyFridgeOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;

    [DataField]
    public float Range = 30f;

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
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        var fridges = _lookup.GetEntitiesInRange<SmartFridgeComponent>(ownerXform.Coordinates, Range);

        if (fridges.Count == 0)
            return (false, null);

        EntityUid bestFridge = default;
        var bestDist = float.MaxValue;

        foreach (var fridge in fridges)
        {
            var fridgeXform = _entMan.GetComponent<TransformComponent>(fridge);
            var dist = (ownerPos - _xformSystem.GetWorldPosition(fridgeXform)).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                bestFridge = fridge;
            }
        }

        if (bestFridge == default)
            return (false, null);

        var targetXform = _entMan.GetComponent<TransformComponent>(bestFridge);
        return (true, new Dictionary<string, object>
        {
            { "Target", bestFridge },
            { "TargetCoordinates", targetXform.Coordinates },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        var fridges = _lookup.GetEntitiesInRange<SmartFridgeComponent>(ownerXform.Coordinates, Range);

        if (fridges.Count == 0)
            return HTNOperatorStatus.Failed;

        EntityUid bestFridge = default;
        var bestDist = float.MaxValue;

        foreach (var fridge in fridges)
        {
            var fridgeXform = _entMan.GetComponent<TransformComponent>(fridge);
            var dist = (ownerPos - _xformSystem.GetWorldPosition(fridgeXform)).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                bestFridge = fridge;
            }
        }

        if (bestFridge == default)
            return HTNOperatorStatus.Failed;

        var targetXform = _entMan.GetComponent<TransformComponent>(bestFridge);
        blackboard.SetValue("Target", bestFridge);
        blackboard.SetValue("TargetCoordinates", targetXform.Coordinates);

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Transfers all items from the NPC's plant bag into a SmartFridge container.
/// </summary>
public sealed partial class StoreBagInFridgeOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;
    private SharedContainerSystem _containerSystem = default!;
    private InventorySystem _inventorySystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _containerSystem = sysManager.GetEntitySystem<SharedContainerSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var fridge, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<SmartFridgeComponent>(fridge, out var fridgeComp))
            return HTNOperatorStatus.Failed;

        if (!_containerSystem.TryGetContainer(fridge, fridgeComp.Container, out var fridgeContainer))
            return HTNOperatorStatus.Failed;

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

        var items = new List<EntityUid>();
        foreach (var entry in storageComp.StoredItems)
        {
            items.Add(entry.Key);
        }

        if (items.Count == 0)
            return HTNOperatorStatus.Failed;

        var transferred = false;
        foreach (var item in items)
        {
            if (!_containerSystem.TryRemoveFromContainer(item))
                continue;

            if (_containerSystem.Insert(item, fridgeContainer))
                transferred = true;
        }

        return transferred ? HTNOperatorStatus.Finished : HTNOperatorStatus.Failed;
    }
}

/// <summary>
/// Retrieves an item from a smart fridge's container and puts it in the NPC's hand.
/// Filters by ProduceOwnerComponent to match the current DeliveryRequested order's requester.
/// </summary>
public sealed partial class RetrieveFromFridgeOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;
    private SharedContainerSystem _containerSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _containerSystem = sysManager.GetEntitySystem<SharedContainerSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var fridge, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<SmartFridgeComponent>(fridge, out var fridgeComp))
            return HTNOperatorStatus.Failed;

        if (!_containerSystem.TryGetContainer(fridge, fridgeComp.Container, out var container))
            return HTNOperatorStatus.Failed;

        if (container.ContainedEntities.Count == 0)
            return HTNOperatorStatus.Failed;

        EntityUid? requester = null;
        string? orderPlantName = null;
        if (_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
        {
            foreach (var order in conv.Orders)
            {
                if (order.Status == OrderStatus.DeliveryRequested)
                {
                    requester = order.Requester;
                    orderPlantName = order.PlantName;
                    break;
                }
            }
        }

        EntityUid item = default;
        if (requester != null)
        {
            foreach (var entity in container.ContainedEntities)
            {
                if (_entMan.TryGetComponent<ProduceOwnerComponent>(entity, out var ownerComp) &&
                    ownerComp.Owner == requester.Value)
                {
                    if (orderPlantName != null &&
                        _entMan.TryGetComponent<ProduceComponent>(entity, out var produce) &&
                        produce.Seed != null &&
                        !produce.Seed.DisplayName.Contains(orderPlantName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    item = entity;
                    break;
                }
            }
        }

        if (item == default)
            item = container.ContainedEntities[0];

        if (!_containerSystem.TryRemoveFromContainer(item))
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryPickupAnyHand(owner, item, checkActionBlocker: false, animate: false))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// After storing produce in fridge, checks if the plant is persistent (HarvestType.Repeat).
/// If Repeat → loops order back to Growing. If NoRepeat → sets order to InFridge.
/// </summary>
public sealed partial class MarkOrderAfterStoreOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        foreach (var order in conv.Orders)
        {
            if (order.Status != OrderStatus.Harvested)
                continue;

            var isPersistent = false;
            if (order.TrayEntity != null &&
                _entMan.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph) &&
                ph.Seed?.HarvestRepeat == HarvestType.Repeat)
            {
                isPersistent = true;
            }

            if (isPersistent)
            {
                order.Status = OrderStatus.Growing;
            }
            else
            {
                order.Status = OrderStatus.InFridge;
            }

            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }
}

// ── Delivery Operators ──────────────────────────────────────────

/// <summary>
/// Finds the requesting player for a DeliveryRequested order
/// and sets Target + TargetCoordinates on the blackboard.
/// </summary>
public sealed partial class SelectPlayerOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var convComp))
            return (false, null);

        foreach (var order in convComp.Orders)
        {
            if (order.Status != OrderStatus.DeliveryRequested)
                continue;

            if (!_entMan.EntityExists(order.Requester))
                continue;

            var playerXform = _entMan.GetComponent<TransformComponent>(order.Requester);
            return (true, new Dictionary<string, object>
            {
                { "Target", order.Requester },
                { "TargetCoordinates", playerXform.Coordinates },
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
            if (order.Status != OrderStatus.DeliveryRequested)
                continue;

            if (!_entMan.EntityExists(order.Requester))
                continue;

            var playerXform = _entMan.GetComponent<TransformComponent>(order.Requester);
            blackboard.SetValue("Target", order.Requester);
            blackboard.SetValue("TargetCoordinates", playerXform.Coordinates);
            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }
}

/// <summary>
/// Delivers the NPC's active hand item to the target player.
/// Tries to place in the player's hand first; if their hands are full, drops at their feet.
/// </summary>
public sealed partial class DeliverToPlayerOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;
    private SharedTransformSystem _xformSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var player, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryGetActiveItem(owner, out var item))
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryDrop(owner, item.Value, checkActionBlocker: false))
            return HTNOperatorStatus.Failed;

        if (_handsSystem.TryPickupAnyHand(player, item.Value, checkActionBlocker: false, animate: false))
            return HTNOperatorStatus.Finished;

        var playerCoords = _entMan.GetComponent<TransformComponent>(player).Coordinates;
        _xformSystem.SetCoordinates(item.Value, playerCoords);

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// After delivering produce to a player, increments DeliveredCount.
/// If more deliveries needed, keeps DeliveryRequested. Otherwise marks Complete (or Growing for persistent).
/// </summary>
public sealed partial class MarkOrderAfterDeliverOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        foreach (var order in conv.Orders)
        {
            if (order.Status != OrderStatus.DeliveryRequested)
                continue;

            order.DeliveredCount++;

            if (order.DeliveredCount < order.RequestedQuantity)
            {
                return HTNOperatorStatus.Finished;
            }

            var isPersistent = false;
            if (order.TrayEntity != null &&
                _entMan.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph) &&
                ph.Seed?.HarvestRepeat == HarvestType.Repeat)
            {
                isPersistent = true;
            }

            if (isPersistent)
            {
                order.Status = OrderStatus.Growing;
            }
            else
            {
                order.Status = OrderStatus.Complete;
            }

            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }
}

/// <summary>
/// Transitions the first order matching FromStatus to ToStatus.
/// </summary>
public sealed partial class MarkOrderStatusOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField(required: true)]
    public OrderStatus FromStatus;

    [DataField(required: true)]
    public OrderStatus ToStatus;

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        foreach (var order in conv.Orders)
        {
            if (order.Status == FromStatus)
            {
                order.Status = ToStatus;
                return HTNOperatorStatus.Finished;
            }
        }

        return HTNOperatorStatus.Failed;
    }
}
