using Content.Server.Botany.Components;
using Content.Server.NPC.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.Storage;

namespace Content.Server.NPC.HTN.Preconditions;

/// <summary>
/// Returns true if the NPC has at least one order with the specified status.
/// </summary>
public sealed partial class HasOrderPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField(required: true)]
    public OrderStatus Status;

    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        if (!_entMan.TryGetComponent<GardenerConversationComponent>(owner, out var convComp))
            return Invert;

        foreach (var order in convComp.Orders)
        {
            if (order.Status == Status)
                return !Invert;
        }

        return Invert;
    }
}

/// <summary>
/// Returns true if the NPC has a Storage entity (plant bag) with items.
/// Checks hands first, then belt slot.
/// </summary>
public sealed partial class BagHasItemsPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        var handsSystem = _entMan.System<SharedHandsSystem>();

        foreach (var handId in handsSystem.EnumerateHands(owner))
        {
            var held = handsSystem.GetHeldItem(owner, handId);
            if (held is { } heldEnt &&
                _entMan.TryGetComponent<StorageComponent>(heldEnt, out var storage) &&
                storage.StoredItems.Count > 0)
            {
                return !Invert;
            }
        }

        var inventorySystem = _entMan.System<InventorySystem>();
        if (inventorySystem.TryGetSlotEntity(owner, "belt", out var beltItem) &&
            _entMan.TryGetComponent<StorageComponent>(beltItem, out var beltStorage) &&
            beltStorage.StoredItems.Count > 0)
        {
            return !Invert;
        }

        return Invert;
    }
}

/// <summary>
/// Returns true if the NPC has a seed packet (entity with SeedComponent)
/// in their active hand or backpack storage.
/// </summary>
public sealed partial class HasSeedPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        var handsSystem = _entMan.System<SharedHandsSystem>();
        if (handsSystem.TryGetActiveItem(owner, out var activeItem) &&
            _entMan.HasComponent<SeedComponent>(activeItem.Value))
        {
            return !Invert;
        }

        var inventorySystem = _entMan.System<InventorySystem>();
        if (inventorySystem.TryGetSlotEntity(owner, "back", out var backpack) &&
            _entMan.TryGetComponent<StorageComponent>(backpack, out var storage))
        {
            foreach (var item in storage.Container.ContainedEntities)
            {
                if (_entMan.HasComponent<SeedComponent>(item))
                    return !Invert;
            }
        }

        return Invert;
    }
}

/// <summary>
/// Returns true if the NPC is holding an entity with ProduceComponent in their active hand.
/// </summary>
public sealed partial class HoldingProducePrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        var handsSystem = _entMan.System<SharedHandsSystem>();

        if (handsSystem.TryGetActiveItem(owner, out var activeItem) &&
            _entMan.HasComponent<ProduceComponent>(activeItem.Value))
        {
            return !Invert;
        }

        return Invert;
    }
}
