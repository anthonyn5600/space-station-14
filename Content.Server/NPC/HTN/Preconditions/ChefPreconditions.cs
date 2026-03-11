using Content.Server.NPC.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Server.Kitchen.Components;
using Robust.Shared.Timing;
using System.Linq;

namespace Content.Server.NPC.HTN.Preconditions;

/// <summary>
/// Checks if the chef has a CurrentTask with the specified status.
/// Reads from blackboard key "ChefTaskStatus" (synced by ChefConversationSystem)
/// to avoid unreliable component access on the HTN planning background thread.
/// </summary>
public sealed partial class ChefTaskStatusPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField(required: true)]
    public CookTaskStatus Status;

    [DataField]
    public bool Invert;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        // Prefer blackboard value (thread-safe, synced every tick).
        if (blackboard.TryGetValue<int>("ChefTaskStatus", out var bbStatus, _entMan))
        {
            // If the task is stuck, reject all status-specific branches so the
            // select-task branch (NoActiveChefTaskPrecondition) can fire instead.
            if (!Invert
                && blackboard.TryGetValue<bool>("ChefTaskStuck", out var stuck, _entMan)
                && stuck)
            {
                return false;
            }

            var result = bbStatus == (int)Status;
            return result ^ Invert;
        }

        // Fallback to component (for tests that don't use the sync system).
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv))
            return Invert;

        var compResult = conv.CurrentTask != null && conv.CurrentTask.Status == Status;
        return compResult ^ Invert;
    }
}

/// <summary>
/// Checks if the chef has no active cook task.
/// Reads from blackboard keys "ChefTaskStatus" and "ChefTaskStuck"
/// (synced by ChefConversationSystem on the main thread).
/// </summary>
public sealed partial class NoActiveChefTaskPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        // All reads are from the blackboard (thread-safe, synced on main thread).
        if (!blackboard.TryGetValue<int>("ChefTaskStatus", out var bbStatus, _entMan))
            return true; // No status synced yet — treat as no task.

        if (bbStatus == -1)
            return true; // No active task.

        // Task exists but has been stuck on the same status for too long.
        if (blackboard.TryGetValue<bool>("ChefTaskStuck", out var stuck, _entMan) && stuck)
            return true;

        return false;
    }
}

/// <summary>
/// Checks if the chef is currently holding an item in their active hand.
/// Reads from blackboard key "ChefHoldingItem" (synced by ChefConversationSystem).
/// </summary>
public sealed partial class ChefHoldingItemPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedHandsSystem _handsSystem = default!;

    [DataField]
    public bool Invert;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        // Prefer blackboard value (thread-safe).
        if (blackboard.TryGetValue<bool>("ChefHoldingItem", out var bbHolding, _entMan))
        {
            return bbHolding ^ Invert;
        }

        // Fallback to system call — check any hand, not just active.
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        var result = _handsSystem.EnumerateHeld(owner).Any();
        return result ^ Invert;
    }
}

/// <summary>
/// Checks if the target microwave is not currently cooking.
/// </summary>
public sealed partial class MicrowaveNotCookingPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>("Target", out var target, _entMan))
            return false;

        return !_entMan.HasComponent<ActiveMicrowaveComponent>(target);
    }
}

/// <summary>
/// Checks if all reagent needs for the current task have been poured.
/// Used to determine when the chef should collect the reaction product.
/// </summary>
public sealed partial class ChefAllReagentsPouredPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        return conv.CurrentTask.ReagentNeeds.Count == 0 ||
               conv.CurrentTask.ReagentNeeds.All(n => n.Poured);
    }
}

/// <summary>
/// Checks if the current task has unpoured reagent needs.
/// </summary>
public sealed partial class ChefHasUnpouredReagentsPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        return conv.CurrentTask.ReagentNeeds.Any(n => !n.Poured);
    }
}

/// <summary>
/// Checks if reagent mixing is done (either no reagent needs, or all are poured).
/// Used for craft steps (Slice/Roll) that should only happen after mixing completes.
/// </summary>
public sealed partial class ChefReagentMixingDonePrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        return conv.CurrentTask.ReagentNeeds.Count == 0 ||
               conv.CurrentTask.ReagentNeeds.All(n => n.Poured);
    }
}

/// <summary>
/// Checks if the current task has a pending (uncompleted) craft step of the specified type.
/// </summary>
public sealed partial class ChefHasPendingCraftStepPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField(required: true)]
    public CraftStepType StepType;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        return conv.CurrentTask.Steps.Any(s => s.Type == StepType && !s.Completed);
    }
}

/// <summary>
/// Checks if the current task's sub-recipe has been completed.
/// Used to route second-pass LoadMicrowave to the stored microwave.
/// </summary>
public sealed partial class ChefSubRecipeCompletePrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        return conv.CurrentTask.SubRecipeComplete;
    }
}

/// <summary>
/// Checks if the current task's next unpoured reagent need is Water.
/// Used to route the chef to a sink instead of a reagent container.
/// </summary>
public sealed partial class ChefNeedsWaterPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        var need = conv.CurrentTask.ReagentNeeds.FirstOrDefault(n => !n.Poured);
        return need != null && need.ReagentId == "Water";
    }
}

/// <summary>
/// Checks if the chef is holding a grindable produce item (e.g., WheatBushel).
/// </summary>
public sealed partial class ChefHoldingGrindablePrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedHandsSystem _handsSystem = default!;

    private static readonly HashSet<string> GrindableItems = new()
    {
        "WheatBushel",
    };

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return false;

        if (!_handsSystem.TryGetActiveItem(owner, out var held))
            return false;

        var meta = _entMan.GetComponent<MetaDataComponent>(held.Value);
        return meta.EntityPrototype?.ID != null && GrindableItems.Contains(meta.EntityPrototype.ID);
    }
}

/// <summary>
/// Checks if there are no pending craft steps (all completed or none exist).
/// Used to gate ChefCollectReactionProductOperator — it should only pick up
/// the reaction product when no slice/roll steps remain.
/// </summary>
public sealed partial class ChefNoPendingCraftStepsPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return true;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return true;

        return conv.CurrentTask.Steps.Count == 0 ||
               conv.CurrentTask.Steps.All(s => s.Completed);
    }
}
