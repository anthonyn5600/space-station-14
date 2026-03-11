using Content.Server.Chat.Systems;
using Content.Server.Interaction;
using Content.Server.Kitchen.EntitySystems;
using Content.Server.NPC.Components;
using Content.Server.NPC.Systems;
using Content.Shared.Chat;
using Content.Server.Nutrition.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.CombatMode;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Server.Kitchen.Components;
using Content.Shared.Kitchen;
using Content.Shared.Storage.Components;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.SmartFridge;
using Content.Shared.VendingMachines;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Content.Shared.Speech;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.Kitchen;

/// <summary>
/// Builds fully-configured CookTasks from recipe plan definitions.
/// Each plan defines VendingNeeds, ReagentNeeds, CraftSteps, and IntermediateProduct
/// so the chef can cook from scratch (vend → mix → craft → microwave → serve).
/// </summary>
public static class ChefRecipePlanBuilder
{
    /// <summary>
    /// Known recipe plans the chef can execute. Each plan defines the full pipeline.
    /// </summary>
    private static readonly RecipePlan[] Plans =
    {
        // Bread: vend flour → pour flour+water → collect dough → microwave
        new("RecipeBread", "bread",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough"),

        // Bun: vend flour → pour flour+water → collect dough → slice → microwave
        new("RecipeBun", "bun",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") }),

        // Bagel: vend flour → pour flour+water → collect dough → slice → roll → microwave
        new("RecipeBagel", "bagel",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[]
            {
                (CraftStepType.Slice, "FoodDough", "FoodDoughSlice"),
                (CraftStepType.Roll, "FoodDoughSlice", "FoodDoughRope"),
            }),

        // Plain burger: bun sub-recipe → get meat from locker → microwave bun+meat
        new("RecipePlainBurger", "plain burger",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") },
            SubRecipeId: "RecipeBun",
            ExtraIngredients: new[] { "FoodMeat" }),

        // Cheeseburger: bun sub-recipe → get meat+cheese from locker → microwave
        new("RecipeCheeseburger", "cheeseburger",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") },
            SubRecipeId: "RecipeBun",
            ExtraIngredients: new[] { "FoodMeat", "FoodCheeseSlice" }),

        // Bacon burger: bun sub-recipe → get bacon+cheese×2 from locker → microwave
        new("RecipeBaconBurger", "bacon burger",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") },
            SubRecipeId: "RecipeBun",
            ExtraIngredients: new[] { "FoodMeatBacon", "FoodCheeseSlice", "FoodCheeseSlice" }),

        // Tofu burger: bun sub-recipe → get tofu slice from locker → microwave
        new("RecipeTofuBurger", "tofu burger",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") },
            SubRecipeId: "RecipeBun",
            ExtraIngredients: new[] { "FoodTofuSlice" }),

        // Soylent burger: bun sub-recipe → get cheese×2+soybeans×2 from locker → microwave
        new("RecipeSoylentBurger", "soylent burger",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") },
            SubRecipeId: "RecipeBun",
            ExtraIngredients: new[] { "FoodCheeseSlice", "FoodCheeseSlice", "FoodSoybeans", "FoodSoybeans" }),

        // ── Simple produce recipes (no sub-recipe, no reagents) ──
        // GatherRaw finds the ingredient via the recipe's IngredientsSolids.

        // Popcorn: just microwave corn. Recipe: FoodCorn:1 → FoodSnackPopcorn
        new("RecipePopcorn", "popcorn"),

        // Onion rings: microwave onion slices. Recipe: FoodOnionSlice:1 → FoodOnionRings
        new("RecipeOnionRings", "onion rings"),

        // ── Complex produce recipes (bun sub-recipe + produce) ──

        // Big bite burger: bun sub-recipe → get meat×2 + cheese + tomato + onion slices → microwave
        // Actual recipe: FoodBreadBun:1 + FoodMeat:2 + FoodCheeseSlice:1 + FoodTomato:1 + FoodOnionSlice:2
        new("RecipeBigBiteBurger", "big bite burger",
            VendItems: new[] { ("ReagentContainerFlour", "VendingMachineChefvend") },
            Reagents: new[] { ("Flour", 15f), ("Water", 10f) },
            IntermediateProduct: "FoodDough",
            CraftSteps: new[] { (CraftStepType.Slice, "FoodDough", "FoodDoughSlice") },
            SubRecipeId: "RecipeBun",
            ExtraIngredients: new[] { "FoodMeat", "FoodMeat", "FoodCheeseSlice", "FoodTomato", "FoodOnionSlice", "FoodOnionSlice" }),
    };

    /// <summary>
    /// Recipe plan data record.
    /// </summary>
    private record RecipePlan(
        string RecipeId,
        string RecipeName,
        (string ItemProto, string VendorProto)[]? VendItems = null,
        (string ReagentId, float Amount)[]? Reagents = null,
        string? IntermediateProduct = null,
        (CraftStepType Type, string TargetItem, string ResultItem)[]? CraftSteps = null,
        string? SubRecipeId = null,
        string[]? ExtraIngredients = null);

    /// <summary>
    /// Gets the list of known recipe IDs the chef can plan.
    /// </summary>
    public static IReadOnlyList<string> KnownRecipeIds
    {
        get
        {
            var ids = new string[Plans.Length];
            for (var i = 0; i < Plans.Length; i++)
                ids[i] = Plans[i].RecipeId;
            return ids;
        }
    }

    /// <summary>
    /// Builds a fully configured CookTask from a recipe plan.
    /// Returns null if no plan exists for the given recipe ID.
    /// </summary>
    public static CookTask? BuildCookTask(string recipeId, EntityUid? requester = null)
    {
        RecipePlan? plan = null;
        foreach (var p in Plans)
        {
            if (p.RecipeId == recipeId)
            {
                plan = p;
                break;
            }
        }

        if (plan == null)
            return null;

        var task = new CookTask
        {
            RecipeId = plan.SubRecipeId ?? plan.RecipeId,
            RecipeName = plan.RecipeName,
            Requester = requester,
            IntermediateProduct = plan.IntermediateProduct,
            MainRecipeId = plan.SubRecipeId != null ? plan.RecipeId : null,
        };

        // Add vending needs.
        if (plan.VendItems != null)
        {
            foreach (var (itemProto, vendorProto) in plan.VendItems)
            {
                task.VendingNeeds.Add(new VendingNeed
                {
                    ItemPrototype = itemProto,
                    VendorPrototype = vendorProto,
                });
            }
        }

        // Add reagent needs.
        if (plan.Reagents != null)
        {
            foreach (var (reagentId, amount) in plan.Reagents)
            {
                task.ReagentNeeds.Add(new ReagentNeed
                {
                    ReagentId = reagentId,
                    Amount = amount,
                });
            }
        }

        // Add craft steps.
        if (plan.CraftSteps != null)
        {
            foreach (var (type, target, result) in plan.CraftSteps)
            {
                task.Steps.Add(new CraftStep
                {
                    Type = type,
                    TargetItem = target,
                    ResultItem = result,
                });
            }
        }

        // Add extra ingredients (from any source: vendor, locker, ground).
        if (plan.ExtraIngredients != null)
        {
            foreach (var itemProto in plan.ExtraIngredients)
            {
                task.ExtraIngredients.Add(new ExtraIngredientNeed
                {
                    ItemPrototype = itemProto,
                });
            }
        }

        // Set initial status based on what's needed.
        if (task.VendingNeeds.Count > 0)
            task.Status = CookTaskStatus.GatherVendItems;
        else if (task.ReagentNeeds.Count > 0 || task.Steps.Count > 0)
            task.Status = CookTaskStatus.PrepareIntermediates;
        else
            task.Status = CookTaskStatus.GatherRaw;

        return task;
    }

    /// <summary>
    /// Checks if a recipe ID has a known plan.
    /// </summary>
    public static bool HasPlan(string recipeId)
    {
        foreach (var p in Plans)
        {
            if (p.RecipeId == recipeId)
                return true;
        }
        return false;
    }
}

/// <summary>
/// Shared helper for acquiring ingredients from any available source: ground → vendor → locker → SmartFridge.
/// Prefers ground items to avoid wasting vendor stock (e.g. reusing a partially-used flour bag).
/// Used by both ChefVendItemOperator and ChefTakeFromStorageOperator.
/// </summary>
public static class ChefIngredientHelper
{
    /// <summary>
    /// Tries to acquire an item by prototype ID from any source: ground → vendor → locker → SmartFridge.
    /// Spawns/removes the item and picks it up into the owner's hand.
    /// When minSolutionVolume > 0, ground solution containers must have at least that much reagent.
    /// Returns true if successful.
    /// </summary>
    public static bool TryAcquireItem(
        EntityUid owner,
        string itemPrototype,
        float range,
        IEntityManager entMan,
        EntityLookupSystem lookup,
        SharedTransformSystem xformSystem,
        SharedHandsSystem handsSystem,
        SharedVendingMachineSystem vendingSystem,
        SharedEntityStorageSystem storageSystem,
        float minSolutionVolume = 0f)
    {
        var ownerXform = entMan.GetComponent<TransformComponent>(owner);

        // 1. Try ground first (reuse existing items before vending new ones).
        var solutionSystem = entMan.System<SharedSolutionContainerSystem>();
        foreach (var nearby in lookup.GetEntitiesInRange(ownerXform.Coordinates, range))
        {
            if (nearby == owner)
                continue;

            var meta = entMan.GetComponent<MetaDataComponent>(nearby);
            if (meta.EntityPrototype?.ID != itemPrototype)
                continue;

            // Skip items inside containers.
            var nearbyXform = entMan.GetComponent<TransformComponent>(nearby);
            if (nearbyXform.ParentUid != nearbyXform.GridUid)
                continue;

            // For solution containers: check minimum volume or skip empty ones.
            if (minSolutionVolume > 0)
            {
                if (!HasSufficientSolution(entMan, solutionSystem, nearby, minSolutionVolume))
                    continue;
            }
            else if (IsEmptySolutionContainer(entMan, solutionSystem, nearby))
                continue;

            if (handsSystem.TryPickupAnyHand(owner, nearby, checkActionBlocker: false, animate: false))
                return true;
        }

        // 2. Try vendor.
        foreach (var (uid, vendComp) in lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, range))
        {
            var available = vendingSystem.GetAvailableInventory(uid, vendComp);
            foreach (var entry in available)
            {
                if (entry.ID != itemPrototype)
                    continue;

                var xform = entMan.GetComponent<TransformComponent>(uid);
                var item = entMan.SpawnEntity(entry.ID, xform.Coordinates);

                if (handsSystem.TryPickupAnyHand(owner, item, checkActionBlocker: false, animate: false))
                {
                    entry.Amount--;
                    return true;
                }

                entMan.DeleteEntity(item);
                break;
            }
        }

        // 3. Try locker (EntityStorage).
        foreach (var (uid, storage) in lookup.GetEntitiesInRange<EntityStorageComponent>(ownerXform.Coordinates, range))
        {
            EntityUid? targetItem = null;
            foreach (var contained in storage.Contents.ContainedEntities)
            {
                var meta = entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype?.ID == itemPrototype)
                {
                    targetItem = contained;
                    break;
                }
            }

            if (targetItem == null)
                continue;

            storageSystem.Remove(targetItem.Value, uid, storage);

            if (handsSystem.TryPickupAnyHand(owner, targetItem.Value, checkActionBlocker: false, animate: false))
                return true;
        }

        // 4. Try SmartFridge (only chef-owned items via ProduceOwnerComponent).
        var containerSystem = entMan.System<SharedContainerSystem>();
        foreach (var (fridgeUid, _) in lookup.GetEntitiesInRange<SmartFridgeComponent>(ownerXform.Coordinates, range))
        {
            if (!containerSystem.TryGetContainer(fridgeUid, "smart_fridge_inventory", out var fridgeContainer))
                continue;

            foreach (var contained in fridgeContainer.ContainedEntities)
            {
                var meta = entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype?.ID != itemPrototype)
                    continue;

                // Only take items owned by this chef.
                if (!entMan.TryGetComponent<ProduceOwnerComponent>(contained, out var ownerTag) || ownerTag.Owner != owner)
                    continue;

                // Remove from fridge and pick up.
                containerSystem.Remove(contained, fridgeContainer);
                if (handsSystem.TryPickupAnyHand(owner, contained, checkActionBlocker: false, animate: false))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks if an item prototype is available from any source (ground, vendor, locker, SmartFridge) without acquiring it.
    /// When minSolutionVolume > 0, ground solution containers must have at least that much reagent.
    /// </summary>
    public static bool CanAcquireItem(
        EntityUid owner,
        string itemPrototype,
        float range,
        IEntityManager entMan,
        EntityLookupSystem lookup,
        SharedVendingMachineSystem vendingSystem,
        float minSolutionVolume = 0f)
    {
        var ownerXform = entMan.GetComponent<TransformComponent>(owner);

        // 1. Check ground first (reuse existing items before vending new ones).
        var solutionSystem = entMan.System<SharedSolutionContainerSystem>();
        foreach (var nearby in lookup.GetEntitiesInRange(ownerXform.Coordinates, range))
        {
            if (nearby == owner)
                continue;

            var meta = entMan.GetComponent<MetaDataComponent>(nearby);
            if (meta.EntityPrototype?.ID != itemPrototype)
                continue;

            var nearbyXform = entMan.GetComponent<TransformComponent>(nearby);
            if (nearbyXform.ParentUid != nearbyXform.GridUid)
                continue;

            // For solution containers: check minimum volume or skip empty ones.
            if (minSolutionVolume > 0)
            {
                if (!HasSufficientSolution(entMan, solutionSystem, nearby, minSolutionVolume))
                    continue;
            }
            else if (IsEmptySolutionContainer(entMan, solutionSystem, nearby))
                continue;

            return true;
        }

        // 2. Check vendor.
        foreach (var (uid, vendComp) in lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, range))
        {
            var available = vendingSystem.GetAvailableInventory(uid, vendComp);
            foreach (var entry in available)
            {
                if (entry.ID == itemPrototype)
                    return true;
            }
        }

        // 3. Check locker.
        foreach (var (_, storage) in lookup.GetEntitiesInRange<EntityStorageComponent>(ownerXform.Coordinates, range))
        {
            foreach (var contained in storage.Contents.ContainedEntities)
            {
                var meta = entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype?.ID == itemPrototype)
                    return true;
            }
        }

        // 4. Check SmartFridge (only chef-owned items).
        var containerSystem = entMan.System<SharedContainerSystem>();
        foreach (var (fridgeUid, _) in lookup.GetEntitiesInRange<SmartFridgeComponent>(ownerXform.Coordinates, range))
        {
            if (!containerSystem.TryGetContainer(fridgeUid, "smart_fridge_inventory", out var fridgeContainer))
                continue;

            foreach (var contained in fridgeContainer.ContainedEntities)
            {
                var meta = entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype?.ID != itemPrototype)
                    continue;

                if (!entMan.TryGetComponent<ProduceOwnerComponent>(contained, out var ownerTag) || ownerTag.Owner != owner)
                    continue;

                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Returns true if the entity has a solution container (food/beaker/drink) with at least minVolume.
    /// Used to check if a partially-used reagent container has enough for a recipe.
    /// </summary>
    public static bool HasSufficientSolution(IEntityManager entMan, SharedSolutionContainerSystem solutionSystem, EntityUid uid, float minVolume)
    {
        foreach (var solnName in new[] { "food", "beaker", "drink" })
        {
            if (solutionSystem.TryGetSolution(uid, solnName, out var soln))
                return soln.Value.Comp.Solution.Volume >= FixedPoint2.New(minVolume);
        }
        return true; // Not a solution container — no volume concern.
    }

    /// <summary>
    /// Returns true if the entity has a solution container (food/beaker/drink) with zero volume.
    /// Used to skip empty containers left over from previous recipes.
    /// </summary>
    public static bool IsEmptySolutionContainer(IEntityManager entMan, SharedSolutionContainerSystem solutionSystem, EntityUid uid)
    {
        foreach (var solnName in new[] { "food", "beaker", "drink" })
        {
            if (solutionSystem.TryGetSolution(uid, solnName, out var soln))
                return soln.Value.Comp.Solution.Volume <= FixedPoint2.Zero;
        }
        return false;
    }
}

/// <summary>
/// Selects a recipe from the chef's PriorityQueue (player requests) or picks one autonomously.
/// Creates a fully-configured CookTask using ChefRecipePlanBuilder.
/// For autonomous selection, cycles through known recipe plans.
/// </summary>
public sealed partial class SelectChefRecipeOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedVendingMachineSystem _vendingSystem = default!;
    private InventorySystem _inventorySystem = default!;
    private ChatSystem _chatSystem = default!;
    private IPrototypeManager _protoMan = default!;

    [DataField] public float Range = 15f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _vendingSystem = sysManager.GetEntitySystem<SharedVendingMachineSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
        _chatSystem = sysManager.GetEntitySystem<ChatSystem>();
        _protoMan = IoCManager.Resolve<IPrototypeManager>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv))
            return (false, null);

        if (conv.CurrentTask != null)
            return (true, null);

        // Startup delay: wait a few seconds at round start before acting autonomously.
        // This gives equipment (APCs, vending machines) time to power up.
        if (conv.FirstPlanTime == null)
            conv.FirstPlanTime = _timing.CurTime;

        if (_timing.CurTime < conv.FirstPlanTime.Value + TimeSpan.FromSeconds(conv.StartupDelay))
            return (false, null);

        // Plan if there's a pending player order.
        foreach (var order in conv.PriorityQueue)
        {
            if (order.Status == ChefOrderStatus.Pending)
                return (true, null);
        }

        // Plan if we can autonomously select a recipe (vendor or ingredients nearby).
        if (CanSelectAutonomous(owner))
            return (true, null);

        return (false, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        if (conv.CurrentTask != null)
        {
            // If we reached here, the precondition detected a stuck task — clear it.
            conv.CurrentTask = null;
            conv.LastObservedStatus = null;
        }

        // Check player requests first.
        ChefOrder? rejectedOrder = null;
        foreach (var order in conv.PriorityQueue)
        {
            if (order.Status != ChefOrderStatus.Pending)
                continue;

            order.Status = ChefOrderStatus.Cooking;

            // Try full-chain plan if resources are available.
            var task = TryBuildFeasibleTask(owner, order.RecipeId, order.Requester);

            if (task == null && ChefRecipePlanBuilder.HasPlan(order.RecipeId))
            {
                // Recipe plan exists but ingredients are missing.
                // Try gardener fallback: build the task anyway and check if a crop can supply the missing item.
                var fallbackTask = ChefRecipePlanBuilder.BuildCookTask(order.RecipeId, order.Requester);
                var cropInfo = fallbackTask != null ? ChefCropMapping.FindNeededCrop(fallbackTask) : null;

                if (cropInfo != null && fallbackTask != null && HasGardenerNearby()
                    && ChefCropMapping.CanProcessCrop(cropInfo.Value.Produce, owner, _entMan, _lookup, _vendingSystem, _inventorySystem, Range))
                {
                    // Gardener can supply this ingredient and chef has equipment to process it!
                    fallbackTask.NeededCrop = cropInfo.Value.Crop;
                    fallbackTask.NeededProduce = cropInfo.Value.Produce;
                    fallbackTask.Status = CookTaskStatus.RequestGardener;
                    task = fallbackTask;
                }
                else
                {
                    // No gardener, no crop mapping, or missing equipment — ingredients are truly unavailable.
                    // Reject the order so the chef doesn't loop forever.
                    order.Status = ChefOrderStatus.Pending;
                    rejectedOrder = order;
                    break;
                }
            }

            if (task == null)
            {
                // Fall back to simple GatherRaw (ingredients must be pre-spawned nearby).
                task = new CookTask
                {
                    RecipeId = order.RecipeId,
                    RecipeName = order.RecipeName,
                    Status = CookTaskStatus.GatherRaw,
                    Requester = order.Requester,
                };
            }

            conv.CurrentTask = task;
            return HTNOperatorStatus.Finished;
        }

        if (rejectedOrder != null)
        {
            conv.PriorityQueue.Remove(rejectedOrder);
            return HTNOperatorStatus.Finished;
        }

        // Autonomous: select from known recipe plans.
        var autonomousTask = SelectAutonomousTask(owner, conv);
        if (autonomousTask != null)
        {
            conv.CurrentTask = autonomousTask;
            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }

    private bool CanSelectAutonomous(EntityUid owner)
    {
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);

        // Check if there's a vendor nearby (for full-chain recipes).
        foreach (var (_, _) in _lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, Range))
            return true;

        // Check if there's any known recipe ingredient nearby (for pre-spawned items).
        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null)
                continue;

            if (_entMan.TryGetComponent<TransformComponent>(uid, out var xform) && xform.ParentUid != xform.MapUid)
            {
                if (!_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }

            // Check if this item is a known recipe solid ingredient.
            var protoId = meta.EntityPrototype.ID;
            foreach (var recipeId in ChefRecipePlanBuilder.KnownRecipeIds)
            {
                if (_protoMan.TryIndex<FoodRecipePrototype>(recipeId, out var recipe))
                {
                    if (recipe.IngredientsSolids.ContainsKey(protoId))
                        return true;
                }
            }
        }

        return false;
    }

    private CookTask? SelectAutonomousTask(EntityUid owner, ChefConversationComponent conv)
    {
        // Count food per prototype on serving tables for cap enforcement.
        var foodCounts = GetFoodCountsOnServingTables(owner);

        // First: check for pre-spawned ingredients nearby (simple GatherRaw).
        var simpleTask = FindSimpleRecipeFromNearbyItems(owner);
        if (simpleTask != null)
        {
            // Check if this recipe's output is at cap on tables.
            var finalRecipeId = simpleTask.MainRecipeId ?? simpleTask.RecipeId;
            if (!IsRecipeAtCap(finalRecipeId, foodCounts, conv.MaxPerRecipe))
                return simpleTask;
        }

        // Second: try full-chain from plan builder (vend → mix → cook).
        // Skip recipes that are at cap. If all are at cap, return null → chef idles.
        return TrySelectFromRecipeLoop(owner, conv, foodCounts);
    }

    /// <summary>
    /// Iterates known recipes starting from AutoRecipeIndex, trying feasible task → intermediate
    /// shortcut → gardener fallback. Recipes whose output count on serving tables has reached
    /// MaxPerRecipe are skipped.
    /// </summary>
    private CookTask? TrySelectFromRecipeLoop(
        EntityUid owner,
        ChefConversationComponent conv,
        Dictionary<string, int> foodCounts)
    {
        var knownIds = ChefRecipePlanBuilder.KnownRecipeIds;
        if (knownIds.Count == 0)
            return null;

        var startIndex = conv.AutoRecipeIndex % knownIds.Count;

        for (var i = 0; i < knownIds.Count; i++)
        {
            var idx = (startIndex + i) % knownIds.Count;
            var recipeId = knownIds[idx];

            // Skip recipes whose output count on tables has reached the cap.
            if (IsRecipeAtCap(recipeId, foodCounts, conv.MaxPerRecipe))
                continue;

            var task = TryBuildFeasibleTask(owner, recipeId);
            if (task != null)
            {
                conv.AutoRecipeIndex = idx + 1;
                return task;
            }

            // Try intermediate shortcut: reuse ground items (FoodDoughSlice, FoodDough, etc.)
            // to skip vending/mixing phases.
            var shortcutTask = TryBuildIntermediateShortcutTask(owner, recipeId);
            if (shortcutTask != null)
            {
                conv.AutoRecipeIndex = idx + 1;
                return shortcutTask;
            }

            // Try gardener fallback for this recipe (only if a gardener NPC exists and chef has equipment).
            if (HasGardenerNearby())
            {
                var fallbackTask = ChefRecipePlanBuilder.BuildCookTask(recipeId);
                var cropInfo = fallbackTask != null ? ChefCropMapping.FindNeededCrop(fallbackTask) : null;
                if (cropInfo != null && fallbackTask != null
                    && ChefCropMapping.CanProcessCrop(cropInfo.Value.Produce, owner, _entMan, _lookup, _vendingSystem, _inventorySystem, Range))
                {
                    // Verify extra ingredients are available (e.g., meat, cheese for burgers).
                    var extrasOk = true;
                    foreach (var need in fallbackTask.ExtraIngredients)
                    {
                        if (!ChefIngredientHelper.CanAcquireItem(owner, need.ItemPrototype, Range, _entMan, _lookup, _vendingSystem))
                        {
                            extrasOk = false;
                            break;
                        }
                    }
                    if (!extrasOk)
                        continue;

                    if (cropInfo.Value.Produce == "WheatBushel")
                    {
                        // Wheat: blocking — chef must wait for grinding.
                        // Assign mixing bowl now so it's available when the task reaches PrepareIntermediates.
                        if (fallbackTask.ReagentNeeds.Count > 0)
                        {
                            var bowl = FindNearbyMixingBowl(owner);
                            if (bowl == null)
                                continue;
                            fallbackTask.MixingBowl = bowl;
                        }

                        fallbackTask.NeededCrop = cropInfo.Value.Crop;
                        fallbackTask.NeededProduce = cropInfo.Value.Produce;
                        fallbackTask.Status = CookTaskStatus.RequestGardener;
                        conv.AutoRecipeIndex = idx + 1;
                        return fallbackTask;
                    }
                    else
                    {
                        // Non-wheat produce: non-blocking — request and move on.
                        // Produce will appear in SmartFridge later; TryBuildFeasibleTask will find it.
                        if (!GardenerHasActiveOrder(owner, cropInfo.Value.Crop))
                            RequestGardenerGrow(owner, cropInfo.Value.Crop);
                        continue; // Skip this recipe, try next.
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Scans all serving tables in range and returns a count of each food prototype ID.
    /// </summary>
    private Dictionary<string, int> GetFoodCountsOnServingTables(EntityUid owner)
    {
        var result = new Dictionary<string, int>();
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);

        foreach (var (tableUid, _) in _lookup.GetEntitiesInRange<ServingTableMarkerComponent>(ownerXform.Coordinates, Range))
        {
            var tableXform = _entMan.GetComponent<TransformComponent>(tableUid);

            foreach (var nearby in _lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f))
            {
                if (nearby == tableUid)
                    continue;

                var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
                if (meta.EntityPrototype?.ID != null)
                {
                    var id = meta.EntityPrototype.ID;
                    result[id] = result.GetValueOrDefault(id, 0) + 1;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Checks if a recipe's output count on serving tables has reached the per-recipe cap.
    /// </summary>
    private bool IsRecipeAtCap(string recipeId, Dictionary<string, int> foodCounts, int maxPerRecipe)
    {
        if (!_protoMan.TryIndex<FoodRecipePrototype>(recipeId, out var recipe))
            return false;

        return foodCounts.GetValueOrDefault(recipe.Result, 0) >= maxPerRecipe;
    }

    /// <summary>
    /// Checks if any gardener NPC with GardenerConversationComponent exists.
    /// </summary>
    private bool HasGardenerNearby()
    {
        var query = _entMan.EntityQueryEnumerator<GardenerConversationComponent>();
        return query.MoveNext(out _, out _);
    }

    /// <summary>
    /// Checks if any gardener has an active (non-complete) order for the given crop from this chef.
    /// </summary>
    private bool GardenerHasActiveOrder(EntityUid chef, string cropName)
    {
        var gardQuery = _entMan.EntityQueryEnumerator<GardenerConversationComponent>();
        while (gardQuery.MoveNext(out _, out var gardComp))
        {
            foreach (var order in gardComp.Orders)
            {
                if (order.Requester == chef
                    && order.PlantName == cropName
                    && order.Status != OrderStatus.Complete)
                    return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Sends a non-blocking grow request to the nearest gardener via ListenEvent.
    /// Does not block the chef — just fires the request and moves on.
    /// </summary>
    private void RequestGardenerGrow(EntityUid chef, string cropName)
    {
        var gardQuery = _entMan.EntityQueryEnumerator<GardenerConversationComponent>();
        while (gardQuery.MoveNext(out var gardUid, out _))
        {
            // Speak the request (visible to players).
            _chatSystem.TrySendInGameICMessage(chef,
                $"Hey gardener, can you grow some {cropName} for me?",
                InGameICChatType.Speak, hideChat: false, hideLog: false);

            // Raise ListenEvent so the gardener's conversation system processes it.
            var ev = new ListenEvent($"gardener, can you grow some {cropName}", chef);
            _entMan.EventBus.RaiseLocalEvent(gardUid, ev);
            break; // Only request from the first gardener found.
        }
    }

    /// <summary>
    /// Scans nearby items to find a recipe whose solid ingredients are already on the ground.
    /// Returns a simple GatherRaw task if found.
    /// </summary>
    private CookTask? FindSimpleRecipeFromNearbyItems(EntityUid owner)
    {
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var nearbyProtos = new HashSet<string>();

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null)
                continue;

            if (_entMan.TryGetComponent<TransformComponent>(uid, out var xform) && xform.ParentUid != xform.MapUid)
            {
                if (!_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }

            nearbyProtos.Add(meta.EntityPrototype.ID);
        }

        // Check known recipes for matching solid ingredients.
        foreach (var recipeId in ChefRecipePlanBuilder.KnownRecipeIds)
        {
            if (!_protoMan.TryIndex<FoodRecipePrototype>(recipeId, out var recipe))
                continue;

            var hasAll = true;
            foreach (var (solidId, _) in recipe.IngredientsSolids)
            {
                if (!nearbyProtos.Contains(solidId))
                {
                    hasAll = false;
                    break;
                }
            }

            if (hasAll && recipe.IngredientsSolids.Count > 0)
            {
                return new CookTask
                {
                    RecipeId = recipeId,
                    RecipeName = recipe.Name.ToLowerInvariant().Replace(" recipe", "").Trim(),
                    Status = CookTaskStatus.GatherRaw,
                };
            }
        }

        return null;
    }

    /// <summary>
    /// Tries to build a full-chain CookTask from the plan builder, checking that
    /// required resources (mixing bowl, vendor) are available nearby.
    /// Returns null if the plan is not feasible.
    /// </summary>
    private CookTask? TryBuildFeasibleTask(EntityUid owner, string recipeId, EntityUid? requester = null)
    {
        var task = ChefRecipePlanBuilder.BuildCookTask(recipeId, requester);
        if (task == null)
            return null;

        // Check mixing bowl availability for reagent recipes.
        if (task.ReagentNeeds.Count > 0)
        {
            var bowl = FindNearbyMixingBowl(owner);
            if (bowl == null)
                return null;
            task.MixingBowl = bowl;
        }

        // Check extra ingredients availability (from any source: vendor, locker, ground).
        foreach (var need in task.ExtraIngredients)
        {
            if (!ChefIngredientHelper.CanAcquireItem(owner, need.ItemPrototype, Range, _entMan, _lookup, _vendingSystem))
                return null;
        }

        // Check vending needs availability (from any source: ground, vendor, locker).
        // For reagent containers, require sufficient volume to avoid picking up near-empty bags.
        foreach (var need in task.VendingNeeds)
        {
            float minVol = 0f;
            foreach (var rn in task.ReagentNeeds)
            {
                if (need.ItemPrototype.Contains(rn.ReagentId, StringComparison.OrdinalIgnoreCase))
                {
                    minVol = rn.Amount;
                    break;
                }
            }
            if (!ChefIngredientHelper.CanAcquireItem(owner, need.ItemPrototype, Range, _entMan, _lookup, _vendingSystem, minSolutionVolume: minVol))
                return null;
        }

        // For GatherRaw-only recipes (no vending, no reagents, no craft steps — e.g. popcorn,
        // onion rings), verify the recipe's solid ingredients are actually nearby.
        // Without this check, the task is created but the GatherRaw HTN branch can't find the
        // ingredient, leaving the chef stuck with htn=no_plan for 30s until the timeout fires.
        if (task.Status == CookTaskStatus.GatherRaw
            && _protoMan.TryIndex<FoodRecipePrototype>(task.RecipeId, out var recipe))
        {
            foreach (var solidId in recipe.IngredientsSolids.Keys)
            {
                if (!ChefIngredientHelper.CanAcquireItem(owner, solidId, Range, _entMan, _lookup, _vendingSystem))
                    return null;
            }
        }

        return task;
    }

    /// <summary>
    /// Tries to build a shortcut CookTask when an intermediate product (from a craft step
    /// or reaction) is found on the ground nearby. Skips vending and reagent phases entirely.
    /// </summary>
    private CookTask? TryBuildIntermediateShortcutTask(EntityUid owner, string recipeId)
    {
        var task = ChefRecipePlanBuilder.BuildCookTask(recipeId);
        if (task == null || task.Steps.Count == 0)
            return null; // No craft steps → FindSimpleRecipeFromNearbyItems handles direct solids.

        // Validate extra ingredients (meat, cheese for burgers).
        foreach (var need in task.ExtraIngredients)
        {
            if (!ChefIngredientHelper.CanAcquireItem(owner, need.ItemPrototype, Range, _entMan, _lookup, _vendingSystem))
                return null;
        }

        // Collect serving table positions so we can exclude items sitting on them.
        // Items on serving tables are finished food — not valid intermediates for shortcuts.
        var servingTablePositions = new HashSet<Vector2i>();
        var tableQuery = _entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
        while (tableQuery.MoveNext(out _, out _, out var tableXform))
        {
            var tPos = tableXform.Coordinates.Position;
            servingTablePositions.Add(new Vector2i((int) MathF.Floor(tPos.X), (int) MathF.Floor(tPos.Y)));
        }

        // Scan nearby ground items, excluding items on serving tables.
        // Use a tight radius (6 tiles) so we don't find items behind walls in adjacent rooms.
        const float shortcutRange = 6f;
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var nearbyProtos = new HashSet<string>();
        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, shortcutRange))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null)
                continue;

            if (!_entMan.TryGetComponent<TransformComponent>(uid, out var xform))
                continue;

            if (xform.ParentUid != xform.MapUid
                && !_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                continue;

            // Skip items on serving tables — they're finished food, not valid intermediates.
            var iPos = xform.Coordinates.Position;
            if (servingTablePositions.Contains(new Vector2i((int) MathF.Floor(iPos.X), (int) MathF.Floor(iPos.Y))))
                continue;

            nearbyProtos.Add(meta.EntityPrototype.ID);
        }

        // Check craft step outputs from last to first (prefer most-processed intermediate).
        for (var i = task.Steps.Count - 1; i >= 0; i--)
        {
            var step = task.Steps[i];
            if (step.ResultItem == null || !nearbyProtos.Contains(step.ResultItem))
                continue;

            // Mark steps 0..i as completed.
            for (var j = 0; j <= i; j++)
                task.Steps[j].Completed = true;

            // Skip vending/reagent phases entirely.
            foreach (var v in task.VendingNeeds)
                v.Vended = true;
            foreach (var r in task.ReagentNeeds)
                r.Poured = true;

            // All steps done → GatherRaw (pick up item, microwave it).
            // Some steps remaining → PrepareIntermediates (Roll/Slice, then GatherRaw).
            task.Status = task.Steps.All(s => s.Completed)
                ? CookTaskStatus.GatherRaw
                : CookTaskStatus.PrepareIntermediates;

            return task;
        }

        // Check IntermediateProduct on ground (e.g. FoodDough → all craft steps still pending).
        if (task.IntermediateProduct != null && nearbyProtos.Contains(task.IntermediateProduct))
        {
            foreach (var v in task.VendingNeeds)
                v.Vended = true;
            foreach (var r in task.ReagentNeeds)
                r.Poured = true;
            task.Status = CookTaskStatus.PrepareIntermediates;
            return task;
        }

        return null;
    }

    private static readonly HashSet<string> MixingBowlPrototypes = new()
    {
        "LargeBeaker",
        "ChefE2ETestMixingBowl",
    };

    /// <summary>
    /// Finds a nearby LargeBeaker or Beaker to use as a mixing bowl.
    /// Searches: ground → chef's backpack/belt.
    /// </summary>
    private EntityUid? FindNearbyMixingBowl(EntityUid owner)
    {
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        // 1. Check ground.
        EntityUid? best = null;
        var bestDist = float.MaxValue;

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null)
                continue;

            if (!MixingBowlPrototypes.Contains(meta.EntityPrototype.ID))
                continue;

            // Skip items in containers.
            if (_entMan.TryGetComponent<TransformComponent>(uid, out var xform) && xform.ParentUid != xform.MapUid)
            {
                if (!_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }

            var pos = _xformSystem.GetWorldPosition(uid);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        if (best != null)
            return best;

        // 2. Check chef's backpack/belt.
        foreach (var slot in new[] { "back", "belt" })
        {
            if (!_inventorySystem.TryGetSlotEntity(owner, slot, out var slotEntity))
                continue;
            if (!_entMan.TryGetComponent<Content.Shared.Storage.StorageComponent>(slotEntity.Value, out var storage))
                continue;

            foreach (var item in storage.StoredItems)
            {
                var meta = _entMan.GetComponent<MetaDataComponent>(item.Key);
                if (meta.EntityPrototype != null && MixingBowlPrototypes.Contains(meta.EntityPrototype.ID))
                    return item.Key;
            }
        }

        // 3. Check vending machines.
        foreach (var (uid, vendComp) in _lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, Range))
        {
            var available = _vendingSystem.GetAvailableInventory(uid, vendComp);
            foreach (var entry in available)
            {
                if (MixingBowlPrototypes.Contains(entry.ID))
                    return uid; // Return the vending machine UID as a marker that a bowl is available.
            }
        }

        return null;
    }
}

/// <summary>
/// Finds a nearby item matching the recipe's required solid ingredient and sets Target/TargetCoordinates.
/// For Phase 1, finds any nearby item matching the recipe ingredient prototype ID.
/// </summary>
public sealed partial class ChefFindIngredientOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private IPrototypeManager _protoMan = default!;

    [DataField] public float Range = 15f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _protoMan = IoCManager.Resolve<IPrototypeManager>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return (false, null);

        var neededSolids = GetNeededSolids(conv.CurrentTask);
        if (neededSolids.Count == 0)
            return (false, null);

        var result = FindClosestItem(owner, neededSolids);
        if (result == null)
            return (false, null);

        var targetXform = _entMan.GetComponent<TransformComponent>(result.Value);
        return (true, new Dictionary<string, object>
        {
            { "Target", result.Value },
            { "TargetCoordinates", targetXform.Coordinates },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var neededSolids = GetNeededSolids(conv.CurrentTask);
        if (neededSolids.Count == 0)
            return HTNOperatorStatus.Failed;

        var result = FindClosestItem(owner, neededSolids);
        if (result == null)
            return HTNOperatorStatus.Failed;

        var targetXform = _entMan.GetComponent<TransformComponent>(result.Value);
        blackboard.SetValue("Target", result.Value);
        blackboard.SetValue("TargetCoordinates", targetXform.Coordinates);

        return HTNOperatorStatus.Finished;
    }

    private HashSet<string> GetNeededSolids(CookTask task)
    {
        var needed = new HashSet<string>();

        if (!_protoMan.TryIndex<FoodRecipePrototype>(task.RecipeId, out var recipe))
            return needed;

        foreach (var (solidId, _) in recipe.IngredientsSolids)
        {
            needed.Add(solidId);
        }

        return needed;
    }

    private EntityUid? FindClosestItem(EntityUid owner, HashSet<string> protoIds)
    {
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        EntityUid? best = null;
        var bestDist = float.MaxValue;

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null || !protoIds.Contains(meta.EntityPrototype.ID))
                continue;

            // Skip items already in containers.
            if (_entMan.TryGetComponent<TransformComponent>(uid, out var xform) && xform.ParentUid != xform.MapUid)
            {
                // Check if the item is on the ground (parent is grid).
                if (!_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }

            var pos = _xformSystem.GetWorldPosition(uid);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        return best;
    }
}

/// <summary>
/// Picks up the Target entity into the NPC's hand.
/// Advances task status from GatherRaw to LoadMicrowave after successful pickup.
/// </summary>
public sealed partial class ChefPickUpTargetOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedHandsSystem _handsSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var target, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.EntityExists(target))
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryPickupAnyHand(owner, target, checkActionBlocker: false, animate: false))
            return HTNOperatorStatus.Failed;

        // Advance task: GatherRaw → LoadMicrowave.
        if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) &&
            conv.CurrentTask is { Status: CookTaskStatus.GatherRaw })
        {
            conv.CurrentTask.Status = CookTaskStatus.LoadMicrowave;
        }

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Uses UserInteraction to insert the held item into the microwave (Target).
/// This triggers MicrowaveSystem.OnInteractUsing which moves the item into the microwave container.
/// Then advances task status to Cooking if all ingredients are loaded.
/// </summary>
public sealed partial class ChefLoadMicrowaveOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private InteractionSystem _interactSystem = default!;
    private SharedHandsSystem _handsSystem = default!;
    private SharedCombatModeSystem _combatSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _interactSystem = sysManager.GetEntitySystem<InteractionSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _combatSystem = sysManager.GetEntitySystem<SharedCombatModeSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var microwave, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<TransformComponent>(microwave, out var targetXform))
            return HTNOperatorStatus.Failed;

        // Ensure not in combat mode.
        if (_entMan.TryGetComponent<CombatModeComponent>(owner, out var combatMode))
            _combatSystem.SetInCombatMode(owner, false, combatMode);

        // NPC must be holding the ingredient.
        if (!_handsSystem.TryGetActiveItem(owner, out _))
            return HTNOperatorStatus.Failed;

        // Use held item on microwave — triggers InteractUsingEvent → MicrowaveSystem.OnInteractUsing.
        _interactSystem.UserInteraction(owner, targetXform.Coordinates, microwave);

        // Advance task status and store microwave UID for later use.
        if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) && conv.CurrentTask != null)
        {
            conv.CurrentTask.Microwave = microwave;

            // After sub-recipe completes: check for unretrieved storage needs before cooking.
            if (conv.CurrentTask.SubRecipeComplete && conv.CurrentTask.ExtraIngredients.Any(n => !n.Retrieved))
                conv.CurrentTask.Status = CookTaskStatus.GatherExtraIngredients;
            else
                conv.CurrentTask.Status = CookTaskStatus.Cooking;
        }

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Starts the microwave cooking by calling Wzhzhzh.
/// Sets the cook time from the recipe prototype first.
/// </summary>
public sealed partial class ChefStartCookingOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private MicrowaveSystem _microwaveSystem = default!;
    private IPrototypeManager _protoMan = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _microwaveSystem = sysManager.GetEntitySystem<MicrowaveSystem>();
        _protoMan = IoCManager.Resolve<IPrototypeManager>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var microwave, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<MicrowaveComponent>(microwave, out var microwaveComp))
            return HTNOperatorStatus.Failed;

        // Already cooking?
        if (_entMan.HasComponent<ActiveMicrowaveComponent>(microwave))
            return HTNOperatorStatus.Failed;

        // Set cook time from recipe and store microwave UID for CollectResult.
        if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) &&
            conv.CurrentTask != null)
        {
            conv.CurrentTask.Microwave = microwave;

            if (_protoMan.TryIndex<FoodRecipePrototype>(conv.CurrentTask.RecipeId, out var recipe))
                microwaveComp.CurrentCookTimerTime = recipe.CookTime;
            else
                microwaveComp.CurrentCookTimerTime = 5;
        }
        else
        {
            microwaveComp.CurrentCookTimerTime = 5;
        }

        _microwaveSystem.Wzhzhzh(microwave, microwaveComp, owner);

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Waits for the microwave to finish cooking.
/// Returns Continuing while ActiveMicrowaveComponent exists, Finished when done.
/// Advances task status to CollectResult when cooking completes.
/// </summary>
public sealed partial class ChefWaitForCookingOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        return (true, new Dictionary<string, object> { { "IdleTime", 30f } });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var microwave, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.EntityExists(microwave))
            return HTNOperatorStatus.Failed;

        // Still cooking.
        if (_entMan.HasComponent<ActiveMicrowaveComponent>(microwave))
            return HTNOperatorStatus.Continuing;

        // Cooking done — advance task.
        if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) && conv.CurrentTask != null)
            conv.CurrentTask.Status = CookTaskStatus.CollectResult;

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Picks up the cooked result entity near the microwave (Target).
/// The microwave spawns results at its coordinates after cooking.
/// </summary>
public sealed partial class ChefCollectResultOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedHandsSystem _handsSystem = default!;
    private IPrototypeManager _protoMan = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _protoMan = IoCManager.Resolve<IPrototypeManager>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityUid>("Target", out var microwave, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) || conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        // Find the expected result entity ID from the recipe.
        string? expectedResult = null;
        if (_protoMan.TryIndex<FoodRecipePrototype>(conv.CurrentTask.RecipeId, out var recipe))
            expectedResult = recipe.Result;

        // Look for any food item near the microwave.
        var microwaveXform = _entMan.GetComponent<TransformComponent>(microwave);

        foreach (var uid in _lookup.GetEntitiesInRange(microwaveXform.Coordinates, 1.5f))
        {
            if (uid == microwave || uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null)
                continue;

            // Match by expected result ID, or pick up any food item.
            if (expectedResult != null && meta.EntityPrototype.ID != expectedResult)
                continue;

            if (_handsSystem.TryPickupAnyHand(owner, uid, checkActionBlocker: false, animate: false))
            {
                // Multi-tier: if sub-recipe just completed, transition to second pass.
                if (!conv.CurrentTask.SubRecipeComplete && conv.CurrentTask.MainRecipeId != null)
                {
                    conv.CurrentTask.SubRecipeComplete = true;
                    conv.CurrentTask.RecipeId = conv.CurrentTask.MainRecipeId;
                    conv.CurrentTask.Status = CookTaskStatus.LoadMicrowave;
                }
                else
                {
                    conv.CurrentTask.Status = CookTaskStatus.PlaceOnTable;
                }
                return HTNOperatorStatus.Finished;
            }
        }

        return HTNOperatorStatus.Failed;
    }
}

/// <summary>
/// Sets Target/TargetCoordinates to the microwave stored on the CookTask.
/// Used by the CollectResult branch so the chef returns to the same microwave
/// it used for cooking, instead of re-querying NearbyMicrowaves.
/// </summary>
public sealed partial class ChefFindCookingMicrowaveOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask?.Microwave == null ||
            !_entMan.EntityExists(conv.CurrentTask.Microwave.Value))
            return (false, null);

        var microwave = conv.CurrentTask.Microwave.Value;
        var xform = _entMan.GetComponent<TransformComponent>(microwave);
        return (true, new Dictionary<string, object>
        {
            { "Target", microwave },
            { "TargetCoordinates", xform.Coordinates },
            { "InteractRange", 1.5f },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Combined operator: finds nearest serving table, steers to it, places food, completes task.
/// All logic runs in Update() on the main thread, avoiding HTN planning background thread issues.
/// </summary>
public sealed partial class ChefPlaceOnTableOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedHandsSystem _handsSystem = default!;
    private NPCSteeringSystem _steering = default!;
    private ChatSystem _chatSystem = default!;

    [DataField] public float Range = 30f;

    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished;

    private EntityUid? _targetTable;
    private bool _steeringStarted;
    private int _findTableRetries;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _steering = sysManager.GetEntitySystem<NPCSteeringSystem>();
        _chatSystem = sysManager.GetEntitySystem<ChatSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        _targetTable = null;
        _steeringStarted = false;
        // Don't reset _findTableRetries here — it must persist across plan restarts
        // so the fallback (drop food) can actually trigger after repeated failures.
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        // Phase 1: Find table if not already found.
        if (_targetTable == null)
        {
            _targetTable = FindTable(owner);
            if (_targetTable != null)
                _findTableRetries = 0; // Found a table — reset retry counter.
            if (_targetTable == null)
            {
                _findTableRetries++;
                if (_findTableRetries > 3)
                {
                    // Give up — drop food on the ground and announce.
                    _chatSystem.TrySendInGameICMessage(owner,
                        "No serving table nearby, dropping food on the ground.",
                        InGameICChatType.Speak, hideChat: false, hideLog: false);

                    foreach (var item in _handsSystem.EnumerateHeld(owner))
                    {
                        _handsSystem.TryDrop(owner, item, checkActionBlocker: false);
                        break;
                    }

                    if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var chefConv) && chefConv.CurrentTask != null)
                    {
                        chefConv.CurrentTask.Status = CookTaskStatus.Complete;
                        chefConv.CurrentTask = null;
                    }
                    return HTNOperatorStatus.Finished;
                }
                return HTNOperatorStatus.Failed;
            }
        }

        if (!_entMan.EntityExists(_targetTable.Value))
        {
            _targetTable = null;
            return HTNOperatorStatus.Failed;
        }

        var tableXform = _entMan.GetComponent<TransformComponent>(_targetTable.Value);
        var tableCoords = tableXform.Coordinates;

        // Phase 2: Navigate to table.
        if (!_steeringStarted)
        {
            var comp = _steering.Register(owner, tableCoords);
            comp.Range = 2.0f;
            _steeringStarted = true;
            return HTNOperatorStatus.Continuing;
        }

        // Check steering status.
        if (_entMan.TryGetComponent<NPCSteeringComponent>(owner, out var steeringComp))
        {
            switch (steeringComp.Status)
            {
                case SteeringStatus.Moving:
                    return HTNOperatorStatus.Continuing;
                case SteeringStatus.NoPath:
                    _steering.Unregister(owner);
                    _steeringStarted = false;
                    return HTNOperatorStatus.Failed;
                case SteeringStatus.InRange:
                    // Arrived! Unregister steering and place food.
                    _steering.Unregister(owner);
                    break;
            }
        }

        // Phase 3: Place food on table — check any hand, not just active.
        EntityUid? held = null;
        foreach (var item in _handsSystem.EnumerateHeld(owner))
        {
            held = item;
            break;
        }

        if (held == null)
            return HTNOperatorStatus.Failed;

        if (!_handsSystem.TryDrop(owner, held.Value, checkActionBlocker: false))
            return HTNOperatorStatus.Failed;

        _xformSystem.SetCoordinates(held.Value, tableCoords);

        // Complete the task.
        if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) && conv.CurrentTask != null)
        {
            conv.CurrentTask.Status = CookTaskStatus.Complete;
            conv.CurrentTask = null;
        }

        return HTNOperatorStatus.Finished;
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        _steering.Unregister(owner);
        _steeringStarted = false;
        _targetTable = null;
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        if (_steeringStarted)
            _steering.Unregister(owner);
        _steeringStarted = false;
        _targetTable = null;
    }

    private EntityUid? FindTable(EntityUid owner)
    {
        return FindServingTable(owner, Range, _entMan, _lookup, _xformSystem);
    }

    /// <summary>
    /// Static helper to find the best serving table. Prefers empty tables, falls back to partially filled.
    /// </summary>
    public static EntityUid? FindServingTable(
        EntityUid owner,
        float range,
        IEntityManager entMan,
        EntityLookupSystem lookup,
        SharedTransformSystem xformSystem)
    {
        var ownerXform = entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = xformSystem.GetWorldPosition(ownerXform);

        var tables = lookup.GetEntitiesInRange<ServingTableMarkerComponent>(ownerXform.Coordinates, range);

        EntityUid? bestEmpty = null;
        var bestEmptyDist = float.MaxValue;
        EntityUid? bestPartial = null;
        var bestPartialCount = int.MaxValue;
        var bestPartialDist = float.MaxValue;

        foreach (var (tableUid, tableComp) in tables)
        {
            var tableXform = entMan.GetComponent<TransformComponent>(tableUid);
            var pos = xformSystem.GetWorldPosition(tableXform);
            var dist = (ownerPos - pos).LengthSquared();

            // Count only uncontained items on the same tile as the table.
            // Default LookupFlags.All includes Contained, which picks up
            // DoorElectronics/FirelockElectronics inside nearby doors/firelocks.
            var tableTile = new Vector2i((int) MathF.Floor(pos.X), (int) MathF.Floor(pos.Y));
            var foodCount = 0;
            foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
            {
                if (nearby == tableUid)
                    continue;
                if (!entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby))
                    continue;
                // Only count items on the exact same tile as the serving table.
                var nearbyPos = xformSystem.GetWorldPosition(nearby);
                var nearbyTile = new Vector2i((int) MathF.Floor(nearbyPos.X), (int) MathF.Floor(nearbyPos.Y));
                if (nearbyTile != tableTile)
                    continue;
                foodCount++;
            }

            if (foodCount == 0)
            {
                if (dist < bestEmptyDist)
                {
                    bestEmptyDist = dist;
                    bestEmpty = tableUid;
                }
            }
            else if (foodCount < tableComp.MaxItemsPerTable)
            {
                if (foodCount < bestPartialCount || (foodCount == bestPartialCount && dist < bestPartialDist))
                {
                    bestPartialCount = foodCount;
                    bestPartialDist = dist;
                    bestPartial = tableUid;
                }
            }
        }

        return bestEmpty ?? bestPartial;
    }
}

// ── Gardener Cooperation Operators ───────────────────────────────

/// <summary>
/// Finds the nearest gardener NPC anywhere on the map.
/// Sets GardenerTarget and GardenerCoordinates in the blackboard.
/// No range limit — uses entity query to find any GardenerConversationComponent.
/// </summary>
public sealed partial class ChefFindGardenerOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedTransformSystem _xformSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    private (EntityUid Gardener, EntityCoordinates Coords)? FindGardener(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        EntityUid? bestGardener = null;
        var bestDist = float.MaxValue;

        var query = _entMan.EntityQueryEnumerator<GardenerConversationComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            if (uid == owner)
                continue;

            var pos = _xformSystem.GetWorldPosition(xform);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                bestGardener = uid;
            }
        }

        if (bestGardener == null)
            return null;

        var gardenerXform = _entMan.GetComponent<TransformComponent>(bestGardener.Value);
        return (bestGardener.Value, gardenerXform.Coordinates);
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var result = FindGardener(blackboard);
        if (result == null)
            return (false, null);

        return (true, new Dictionary<string, object>
        {
            { "GardenerTarget", result.Value.Gardener },
            { "GardenerCoordinates", result.Value.Coords },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var result = FindGardener(blackboard);
        if (result == null)
            return HTNOperatorStatus.Failed;

        blackboard.SetValue("GardenerTarget", result.Value.Gardener);
        blackboard.SetValue("GardenerCoordinates", result.Value.Coords);

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Grinds produce (e.g., WheatBushel) into a processed ingredient (e.g., ReagentContainerFlour).
/// Uses direct spawn pattern: destroys the input produce and spawns the output container.
/// Requires the chef to be holding the produce item.
/// </summary>
public sealed partial class ChefGrindProduceOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedHandsSystem _handsSystem = default!;
    private EntityLookupSystem _lookup = default!;

    // Maps produce prototype ID → output container prototype ID.
    // Internal so ChefVendItemOperator can skip items that grinding will provide.
    internal static readonly Dictionary<string, string> GrindRecipes = new()
    {
        { "WheatBushel", "ReagentContainerFlour" },
    };

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_handsSystem.TryGetActiveItem(owner, out var held))
            return HTNOperatorStatus.Failed;

        var meta = _entMan.GetComponent<MetaDataComponent>(held.Value);
        var protoId = meta.EntityPrototype?.ID;
        if (protoId == null || !GrindRecipes.TryGetValue(protoId, out var outputProto))
            return HTNOperatorStatus.Failed;

        // Verify a grinder exists nearby.
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var hasGrinder = false;
        foreach (var _ in _lookup.GetEntitiesInRange<Content.Shared.Kitchen.Components.ReagentGrinderComponent>(ownerXform.Coordinates, 15f))
        {
            hasGrinder = true;
            break;
        }

        if (!hasGrinder)
            return HTNOperatorStatus.Failed;

        // Drop the produce.
        _handsSystem.TryDrop(owner, held.Value, checkActionBlocker: false);

        // Destroy the produce.
        _entMan.DeleteEntity(held.Value);

        // Spawn the output and pick it up.
        var output = _entMan.SpawnEntity(outputProto, ownerXform.Coordinates);
        if (!_handsSystem.TryPickupAnyHand(owner, output, checkActionBlocker: false, animate: false))
        {
            _entMan.DeleteEntity(output);
            return HTNOperatorStatus.Failed;
        }

        // Mark the corresponding VendingNeed as vended (e.g., flour from grinding wheat).
        if (_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) && conv.CurrentTask != null)
        {
            foreach (var vend in conv.CurrentTask.VendingNeeds)
            {
                if (!vend.Vended && vend.ItemPrototype == outputProto)
                {
                    vend.Vended = true;
                    break;
                }
            }

            // If all vending needs are now met, advance to PrepareIntermediates.
            if (conv.CurrentTask.VendingNeeds.All(v => v.Vended) &&
                conv.CurrentTask.Status == CookTaskStatus.GatherVendItems)
            {
                conv.CurrentTask.Status = CookTaskStatus.PrepareIntermediates;
            }
        }

        return HTNOperatorStatus.Finished;
    }
}

// ── Phase 2 Operators ─────────────────────────────────────────────

/// <summary>
/// Acquires a VendingNeed item from any source: vendor → locker → ground.
/// Works at range (no MoveTo needed). Advances task status from GatherVendItems
/// when all items are acquired.
/// </summary>
public sealed partial class ChefVendItemOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedVendingMachineSystem _vendingSystem = default!;
    private SharedEntityStorageSystem _storageSystem = default!;
    private SharedHandsSystem _handsSystem = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;

    [DataField] public float Range = 15f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _vendingSystem = sysManager.GetEntitySystem<SharedVendingMachineSystem>();
        _storageSystem = sysManager.GetEntitySystem<SharedEntityStorageSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    /// <summary>
    /// Gets the next un-vended VendingNeed, skipping any that will be satisfied by grinding
    /// the gardener's produce (e.g., skip flour if the chef is grinding WheatBushel).
    /// </summary>
    private static VendingNeed? GetNextVendNeed(CookTask task)
    {
        // If the task came through the gardener path, the produce will be ground into an item
        // (e.g., WheatBushel → ReagentContainerFlour). Don't vend that item — let the grind path handle it.
        string? grindOutput = null;
        if (task.NeededProduce != null)
            ChefGrindProduceOperator.GrindRecipes.TryGetValue(task.NeededProduce, out grindOutput);

        return task.VendingNeeds.FirstOrDefault(n => !n.Vended && n.ItemPrototype != grindOutput);
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null ||
            conv.CurrentTask.Status != CookTaskStatus.GatherVendItems)
            return (false, null);

        var need = GetNextVendNeed(conv.CurrentTask);
        if (need == null)
            return (false, null);

        // Check if item available from any source.
        var minVol = GetReagentVolumeForVendNeed(conv.CurrentTask, need);
        if (!ChefIngredientHelper.CanAcquireItem(owner, need.ItemPrototype, Range, _entMan, _lookup, _vendingSystem, minSolutionVolume: minVol))
            return (false, null);

        return (true, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var need = GetNextVendNeed(conv.CurrentTask);
        if (need == null)
            return HTNOperatorStatus.Failed;

        var minVol = GetReagentVolumeForVendNeed(conv.CurrentTask, need);
        if (ChefIngredientHelper.TryAcquireItem(owner, need.ItemPrototype, Range,
            _entMan, _lookup, _xformSystem, _handsSystem, _vendingSystem, _storageSystem, minSolutionVolume: minVol))
        {
            need.Vended = true;

            if (conv.CurrentTask.VendingNeeds.All(n => n.Vended))
                conv.CurrentTask.Status = CookTaskStatus.PrepareIntermediates;

            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }

    /// <summary>
    /// Finds the reagent amount a VendingNeed's container must supply.
    /// Matches by convention: prototype "ReagentContainer{X}" maps to reagent "{X}".
    /// Returns 0 if no matching reagent need is found.
    /// </summary>
    private static float GetReagentVolumeForVendNeed(CookTask task, VendingNeed need)
    {
        foreach (var rn in task.ReagentNeeds)
        {
            if (need.ItemPrototype.Contains(rn.ReagentId, StringComparison.OrdinalIgnoreCase))
                return rn.Amount;
        }
        return 0f;
    }
}

/// <summary>
/// Finds a nearby reagent container matching the needed reagent by prototype ID.
/// Searches: backpack → ground → vendor → locker.
/// Sets Target/TargetCoordinates to the container.
/// </summary>
public sealed partial class ChefFindReagentContainerOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedVendingMachineSystem _vendingSystem = default!;
    private SharedEntityStorageSystem _entityStorageSystem = default!;
    private InventorySystem _inventorySystem = default!;
    private SharedSolutionContainerSystem _solutionSystem = default!;

    [DataField] public float Range = 15f;

    /// <summary>
    /// Maps reagent ID → prototype IDs of containers that hold that reagent.
    /// </summary>
    public static readonly Dictionary<string, string[]> ReagentContainers = new()
    {
        { "Flour", new[] { "ReagentContainerFlour", "ReagentContainerFlourSmall" } },
        { "Water", new[] { "ChefWaterBeaker", "Beaker", "LargeBeaker" } },
        { "Cornmeal", new[] { "ReagentContainerCornmeal" } },
        { "Sugar", new[] { "ReagentContainerSugar" } },
        { "Rice", new[] { "ReagentContainerRice" } },
    };

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _vendingSystem = sysManager.GetEntitySystem<SharedVendingMachineSystem>();
        _entityStorageSystem = sysManager.GetEntitySystem<SharedEntityStorageSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
        _solutionSystem = sysManager.GetEntitySystem<SharedSolutionContainerSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        // Ground search (read-only, thread-safe).
        var result = FindContainerOnGround(blackboard);
        if (result != null)
        {
            var xform = _entMan.GetComponent<TransformComponent>(result.Value);
            return (true, new Dictionary<string, object>
            {
                { "Target", result.Value },
                { "TargetCoordinates", xform.Coordinates },
            });
        }

        // Read-only availability check: backpack, vendor, locker.
        if (CanFindContainer(blackboard))
        {
            var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
            var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
            return (true, new Dictionary<string, object>
            {
                { "TargetCoordinates", ownerXform.Coordinates },
            });
        }

        return (false, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var result = FindContainer(blackboard);
        if (result == null)
            return HTNOperatorStatus.Failed;

        var xform = _entMan.GetComponent<TransformComponent>(result.Value);
        blackboard.SetValue("Target", result.Value);
        blackboard.SetValue("TargetCoordinates", xform.Coordinates);

        return HTNOperatorStatus.Finished;
    }

    /// <summary>
    /// Full search: backpack → ground → vendor → locker.
    /// May modify state (vend items, remove from storage). Only call from Update (main thread).
    /// </summary>
    private EntityUid? FindContainer(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return null;

        var need = conv.CurrentTask.ReagentNeeds.FirstOrDefault(n => !n.Poured);
        if (need == null)
            return null;

        if (!ReagentContainers.TryGetValue(need.ReagentId, out var containerProtos))
            return null;

        var containerSet = new HashSet<string>(containerProtos);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var mixingBowl = conv.CurrentTask.MixingBowl;

        // 1. Check backpack (highest priority — chef's own inventory).
        var backpackResult = FindInBackpack(owner, containerSet, mixingBowl, ownerXform);
        if (backpackResult != null)
            return backpackResult;

        // 2. Check ground.
        var groundResult = FindOnGround(owner, containerSet, mixingBowl, ownerXform);
        if (groundResult != null)
            return groundResult;

        // 3. Check vending machines.
        var vendResult = FindInVendor(containerSet, ownerXform);
        if (vendResult != null)
            return vendResult;

        // 4. Check lockers.
        var lockerResult = FindInLocker(containerSet, mixingBowl, ownerXform);
        if (lockerResult != null)
            return lockerResult;

        return null;
    }

    /// <summary>
    /// Ground-only search (read-only, safe for background thread).
    /// </summary>
    private EntityUid? FindContainerOnGround(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return null;

        var need = conv.CurrentTask.ReagentNeeds.FirstOrDefault(n => !n.Poured);
        if (need == null)
            return null;

        if (!ReagentContainers.TryGetValue(need.ReagentId, out var containerProtos))
            return null;

        var containerSet = new HashSet<string>(containerProtos);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var mixingBowl = conv.CurrentTask.MixingBowl;

        return FindOnGround(owner, containerSet, mixingBowl, ownerXform);
    }

    /// <summary>
    /// Read-only check: can a container be found in backpack, vendor, or locker?
    /// Safe for background thread (no state modifications).
    /// </summary>
    private bool CanFindContainer(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return false;

        var need = conv.CurrentTask.ReagentNeeds.FirstOrDefault(n => !n.Poured);
        if (need == null)
            return false;

        if (!ReagentContainers.TryGetValue(need.ReagentId, out var containerProtos))
            return false;

        var containerSet = new HashSet<string>(containerProtos);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var mixingBowl = conv.CurrentTask.MixingBowl;

        // Check backpack (read-only).
        foreach (var slot in new[] { "back", "belt" })
        {
            if (!_inventorySystem.TryGetSlotEntity(owner, slot, out var slotEntity))
                continue;
            if (!_entMan.TryGetComponent<Content.Shared.Storage.StorageComponent>(slotEntity.Value, out var storage))
                continue;
            foreach (var item in storage.StoredItems)
            {
                if (item.Key == mixingBowl) continue;
                var meta = _entMan.GetComponent<MetaDataComponent>(item.Key);
                if (meta.EntityPrototype != null && containerSet.Contains(meta.EntityPrototype.ID))
                    return true;
            }
        }

        // Check vendors (read-only).
        foreach (var (_, vendComp) in _lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, Range))
        {
            var available = _vendingSystem.GetAvailableInventory(vendComp.Owner, vendComp);
            foreach (var entry in available)
            {
                if (containerSet.Contains(entry.ID) && entry.Amount > 0)
                    return true;
            }
        }

        // Check lockers (read-only).
        foreach (var (_, entityStorage) in _lookup.GetEntitiesInRange<EntityStorageComponent>(ownerXform.Coordinates, Range))
        {
            foreach (var contained in entityStorage.Contents.ContainedEntities)
            {
                if (contained == mixingBowl) continue;
                var meta = _entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype != null && containerSet.Contains(meta.EntityPrototype.ID))
                    return true;
            }
        }

        return false;
    }

    private EntityUid? FindInBackpack(EntityUid owner, HashSet<string> containerSet, EntityUid? mixingBowl, TransformComponent ownerXform)
    {
        var containerSystem = _entMan.System<SharedContainerSystem>();

        foreach (var slot in new[] { "back", "belt" })
        {
            if (!_inventorySystem.TryGetSlotEntity(owner, slot, out var slotEntity))
                continue;
            if (!_entMan.TryGetComponent<Content.Shared.Storage.StorageComponent>(slotEntity.Value, out var storage))
                continue;

            foreach (var item in storage.StoredItems)
            {
                if (item.Key == mixingBowl) continue;
                var meta = _entMan.GetComponent<MetaDataComponent>(item.Key);
                if (meta.EntityPrototype == null || !containerSet.Contains(meta.EntityPrototype.ID))
                    continue;

                // Remove from backpack and drop on ground at chef's position.
                containerSystem.TryRemoveFromContainer(item.Key);
                _entMan.GetComponent<TransformComponent>(item.Key).Coordinates = ownerXform.Coordinates;
                return item.Key;
            }
        }

        return null;
    }

    private EntityUid? FindOnGround(EntityUid owner, HashSet<string> containerSet, EntityUid? mixingBowl, TransformComponent ownerXform)
    {
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);
        EntityUid? best = null;
        var bestDist = float.MaxValue;

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner || uid == mixingBowl)
                continue;

            if (_entMan.TryGetComponent<TransformComponent>(uid, out var xform) && xform.ParentUid != xform.MapUid)
            {
                if (!_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype == null || !containerSet.Contains(meta.EntityPrototype.ID))
                continue;

            // Skip empty containers (e.g. leftover from a previous recipe).
            if (IsContainerEmpty(uid))
                continue;

            var pos = _xformSystem.GetWorldPosition(uid);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        return best;
    }

    /// <summary>
    /// Checks if a reagent container entity has no solution volume remaining.
    /// </summary>
    private bool IsContainerEmpty(EntityUid uid)
    {
        return ChefIngredientHelper.IsEmptySolutionContainer(_entMan, _solutionSystem, uid);
    }

    private EntityUid? FindInVendor(HashSet<string> containerSet, TransformComponent ownerXform)
    {
        foreach (var (uid, vendComp) in _lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, Range))
        {
            var available = _vendingSystem.GetAvailableInventory(uid, vendComp);
            foreach (var entry in available)
            {
                if (!containerSet.Contains(entry.ID) || entry.Amount <= 0)
                    continue;

                var vendXform = _entMan.GetComponent<TransformComponent>(uid);
                var item = _entMan.SpawnEntity(entry.ID, vendXform.Coordinates);
                entry.Amount--;
                return item;
            }
        }

        return null;
    }

    private EntityUid? FindInLocker(HashSet<string> containerSet, EntityUid? mixingBowl, TransformComponent ownerXform)
    {
        foreach (var (uid, entityStorage) in _lookup.GetEntitiesInRange<EntityStorageComponent>(ownerXform.Coordinates, Range))
        {
            foreach (var contained in entityStorage.Contents.ContainedEntities)
            {
                if (contained == mixingBowl) continue;
                var meta = _entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype == null || !containerSet.Contains(meta.EntityPrototype.ID))
                    continue;

                _entityStorageSystem.Remove(contained, uid, entityStorage);
                return contained;
            }
        }

        return null;
    }

    /// <summary>
    /// Checks if a container for the given reagent can be found from any source (backpack, ground, vendor, locker).
    /// Read-only — does not modify state. Safe for any thread.
    /// </summary>
    public static bool CanFindContainerForReagent(string reagentId, EntityUid owner, EntityUid mixingBowl,
        IEntityManager entMan, EntityLookupSystem lookup, SharedVendingMachineSystem vendingSystem,
        InventorySystem inventorySystem, float range = 15f)
    {
        if (!ReagentContainers.TryGetValue(reagentId, out var containerProtos))
            return false;

        var containerSet = new HashSet<string>(containerProtos);
        var ownerXform = entMan.GetComponent<TransformComponent>(owner);

        // Check backpack.
        foreach (var slot in new[] { "back", "belt" })
        {
            if (!inventorySystem.TryGetSlotEntity(owner, slot, out var slotEntity))
                continue;
            if (!entMan.TryGetComponent<Content.Shared.Storage.StorageComponent>(slotEntity.Value, out var storage))
                continue;
            foreach (var item in storage.StoredItems)
            {
                if (item.Key == mixingBowl) continue;
                var meta = entMan.GetComponent<MetaDataComponent>(item.Key);
                if (meta.EntityPrototype != null && containerSet.Contains(meta.EntityPrototype.ID))
                    return true;
            }
        }

        // Check ground.
        foreach (var uid in lookup.GetEntitiesInRange(ownerXform.Coordinates, range))
        {
            if (uid == owner || uid == mixingBowl) continue;
            if (entMan.TryGetComponent<TransformComponent>(uid, out var xform) && xform.ParentUid != xform.MapUid)
            {
                if (!entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }
            var meta = entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype != null && containerSet.Contains(meta.EntityPrototype.ID))
                return true;
        }

        // Check vendors.
        foreach (var (_, vendComp) in lookup.GetEntitiesInRange<VendingMachineComponent>(ownerXform.Coordinates, range))
        {
            var available = vendingSystem.GetAvailableInventory(vendComp.Owner, vendComp);
            foreach (var entry in available)
            {
                if (containerSet.Contains(entry.ID) && entry.Amount > 0)
                    return true;
            }
        }

        // Check lockers.
        foreach (var (_, entityStorage) in lookup.GetEntitiesInRange<EntityStorageComponent>(ownerXform.Coordinates, range))
        {
            foreach (var contained in entityStorage.Contents.ContainedEntities)
            {
                if (contained == mixingBowl) continue;
                var meta = entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype != null && containerSet.Contains(meta.EntityPrototype.ID))
                    return true;
            }
        }

        return false;
    }
}

/// <summary>
/// Pours reagents from the held container into the mixing bowl (CookTask.MixingBowl).
/// Uses direct solution system calls (not InteractUsing) for reliability.
/// After pouring, marks the reagent need as completed and drops the empty container.
/// </summary>
public sealed partial class ChefPourReagentsOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedSolutionContainerSystem _solutionSystem = default!;
    private SharedHandsSystem _handsSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _solutionSystem = sysManager.GetEntitySystem<SharedSolutionContainerSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var mixingBowl = conv.CurrentTask.MixingBowl;
        if (mixingBowl == null || !_entMan.EntityExists(mixingBowl.Value))
            return HTNOperatorStatus.Failed;

        // Get the held item.
        if (!_handsSystem.TryGetActiveItem(owner, out var heldNullable))
            return HTNOperatorStatus.Failed;
        var held = heldNullable.Value;

        // Find the next unpoured reagent need.
        var need = conv.CurrentTask.ReagentNeeds.FirstOrDefault(n => !n.Poured);
        if (need == null)
            return HTNOperatorStatus.Failed;

        // Find the source solution in the held container.
        // Try common solution names: "food" (reagent containers), "beaker" (beakers).
        Entity<SolutionComponent>? sourceSoln = null;
        foreach (var solnName in new[] { "food", "beaker", "drink" })
        {
            if (_solutionSystem.TryGetSolution(held, solnName, out var soln))
            {
                sourceSoln = soln;
                break;
            }
        }

        if (sourceSoln == null)
            return HTNOperatorStatus.Failed;

        // Verify the container actually has reagent to pour.
        // Empty containers (e.g. leftover from a previous recipe) should be dropped, not "poured".
        if (sourceSoln.Value.Comp.Solution.Volume <= FixedPoint2.Zero)
        {
            _handsSystem.TryDrop(owner, held, checkActionBlocker: false);
            return HTNOperatorStatus.Failed;
        }

        // Find the target solution in the mixing bowl ("beaker" for beakers).
        if (!_solutionSystem.TryGetSolution(mixingBowl.Value, "beaker", out var targetSoln))
            return HTNOperatorStatus.Failed;

        // Transfer the needed amount.
        var amount = FixedPoint2.New(need.Amount);
        var split = _solutionSystem.SplitSolution(sourceSoln.Value, amount);
        _solutionSystem.AddSolution(targetSoln.Value, split);

        need.Poured = true;

        // Drop the container after pouring.
        _handsSystem.TryDrop(owner, held, checkActionBlocker: false);

        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Picks up the reaction product entity (e.g. FoodDough) near the mixing bowl.
/// After pickup, advances task status from PrepareIntermediates to LoadMicrowave.
/// Only used when there are no pending craft steps (slice/roll).
/// </summary>
public sealed partial class ChefCollectReactionProductOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedHandsSystem _handsSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var expectedProduct = conv.CurrentTask.IntermediateProduct;
        if (string.IsNullOrEmpty(expectedProduct))
            return HTNOperatorStatus.Failed;

        var mixingBowl = conv.CurrentTask.MixingBowl;
        if (mixingBowl == null || !_entMan.EntityExists(mixingBowl.Value))
            return HTNOperatorStatus.Failed;

        // Look for the product entity near the mixing bowl.
        var bowlXform = _entMan.GetComponent<TransformComponent>(mixingBowl.Value);
        foreach (var uid in _lookup.GetEntitiesInRange(bowlXform.Coordinates, 2f))
        {
            if (uid == mixingBowl.Value || uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype?.ID != expectedProduct)
                continue;

            if (_handsSystem.TryPickupAnyHand(owner, uid, checkActionBlocker: false, animate: false))
            {
                conv.CurrentTask.Status = CookTaskStatus.LoadMicrowave;
                return HTNOperatorStatus.Finished;
            }
        }

        return HTNOperatorStatus.Failed;
    }
}

// ── Phase 3 Operators ─────────────────────────────────────────────

/// <summary>
/// Directly slices a nearby food entity matching the current Slice craft step's TargetItem.
/// Reads SliceableFoodComponent to determine slice count and prototype.
/// Spawns slices at the target's location, deletes the original.
/// Advances to GatherRaw when all craft steps are complete.
/// </summary>
public sealed partial class ChefSliceFoodOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;

    [DataField] public float Range = 15f;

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

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return (false, null);

        var step = conv.CurrentTask.Steps.FirstOrDefault(s => s.Type == CraftStepType.Slice && !s.Completed);
        if (step?.TargetItem == null)
            return (false, null);

        var target = FindNearbyByProto(owner, step.TargetItem);
        if (target == null)
            return (false, null);

        return (true, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var step = conv.CurrentTask.Steps.FirstOrDefault(s => s.Type == CraftStepType.Slice && !s.Completed);
        if (step?.TargetItem == null)
            return HTNOperatorStatus.Failed;

        var target = FindNearbyByProto(owner, step.TargetItem);
        if (target == null)
            return HTNOperatorStatus.Failed;

        // Read SliceableFoodComponent for slice count and prototype.
        if (!_entMan.TryGetComponent<SliceableFoodComponent>(target.Value, out var sliceable))
            return HTNOperatorStatus.Failed;

        // Spawn slices at the chef's position (on grid). The target dough may be in the
        // chef's backpack, so its coordinates would reference the backpack entity.
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        for (var i = 0; i < sliceable.TotalCount; i++)
        {
            _entMan.SpawnEntity(sliceable.Slice, ownerXform.Coordinates);
        }

        // Delete original food.
        _entMan.DeleteEntity(target.Value);

        // Mark step completed.
        step.Completed = true;

        // If all craft steps done, advance to GatherRaw.
        if (conv.CurrentTask.Steps.All(s => s.Completed))
            conv.CurrentTask.Status = CookTaskStatus.GatherRaw;

        return HTNOperatorStatus.Finished;
    }

    private EntityUid? FindNearbyByProto(EntityUid owner, string protoId)
    {
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        EntityUid? best = null;
        var bestDist = float.MaxValue;

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype?.ID != protoId)
                continue;

            var pos = _xformSystem.GetWorldPosition(uid);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        return best;
    }
}

/// <summary>
/// Directly transforms a nearby food entity matching the current Roll craft step's TargetItem.
/// Spawns the ResultItem at the target's location and deletes the original.
/// Uses direct spawn (no Construction system DoAfter) for NPC reliability.
/// Advances to GatherRaw when all craft steps are complete.
/// </summary>
public sealed partial class ChefRollFoodOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;

    [DataField] public float Range = 15f;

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

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return (false, null);

        var step = conv.CurrentTask.Steps.FirstOrDefault(s => s.Type == CraftStepType.Roll && !s.Completed);
        if (step?.TargetItem == null)
            return (false, null);

        var target = FindNearbyByProto(owner, step.TargetItem);
        if (target == null)
            return (false, null);

        return (true, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var step = conv.CurrentTask.Steps.FirstOrDefault(s => s.Type == CraftStepType.Roll && !s.Completed);
        if (step?.TargetItem == null || step.ResultItem == null)
            return HTNOperatorStatus.Failed;

        var target = FindNearbyByProto(owner, step.TargetItem);
        if (target == null)
            return HTNOperatorStatus.Failed;

        // Spawn result at the chef's position (on grid). The target may be in the
        // chef's backpack, so its coordinates would reference the backpack entity.
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        _entMan.SpawnEntity(step.ResultItem, ownerXform.Coordinates);

        // Delete original.
        _entMan.DeleteEntity(target.Value);

        // Mark step completed.
        step.Completed = true;

        // If all craft steps done, advance to GatherRaw.
        if (conv.CurrentTask.Steps.All(s => s.Completed))
            conv.CurrentTask.Status = CookTaskStatus.GatherRaw;

        return HTNOperatorStatus.Finished;
    }

    private EntityUid? FindNearbyByProto(EntityUid owner, string protoId)
    {
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        EntityUid? best = null;
        var bestDist = float.MaxValue;

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            var meta = _entMan.GetComponent<MetaDataComponent>(uid);
            if (meta.EntityPrototype?.ID != protoId)
                continue;

            var pos = _xformSystem.GetWorldPosition(uid);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        return best;
    }
}

// ── Sink Operators ──────────────────────────────────────────────────

/// <summary>
/// Finds a nearby sink entity with a DrainableSolution containing Water.
/// Sets Target and TargetCoordinates so the chef can navigate to the sink.
/// </summary>
public sealed partial class ChefFindSinkOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedSolutionContainerSystem _solutionSystem = default!;

    [DataField] public float Range = 15f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _solutionSystem = sysManager.GetEntitySystem<SharedSolutionContainerSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var result = FindSink(blackboard);
        if (result == null)
            return (false, null);

        var xform = _entMan.GetComponent<TransformComponent>(result.Value);
        return (true, new Dictionary<string, object>
        {
            { "Target", result.Value },
            { "TargetCoordinates", xform.Coordinates },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var result = FindSink(blackboard);
        if (result == null)
            return HTNOperatorStatus.Failed;

        var xform = _entMan.GetComponent<TransformComponent>(result.Value);
        blackboard.SetValue("Target", result.Value);
        blackboard.SetValue("TargetCoordinates", xform.Coordinates);

        return HTNOperatorStatus.Finished;
    }

    private EntityUid? FindSink(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        EntityUid? best = null;
        var bestDist = float.MaxValue;

        foreach (var uid in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            if (uid == owner)
                continue;

            // Must have a DrainableSolution.
            if (!_solutionSystem.TryGetDrainableSolution(uid, out _, out var solution))
                continue;

            // Must contain Water.
            if (solution.GetReagentQuantity(new Content.Shared.Chemistry.Reagent.ReagentId("Water", null)) <= FixedPoint2.Zero)
                continue;

            var pos = _xformSystem.GetWorldPosition(uid);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                best = uid;
            }
        }

        return best;
    }
}

/// <summary>
/// Transfers water from a nearby sink's DrainableSolution directly into the mixing bowl.
/// Marks the Water reagent need as poured.
/// Uses direct solution transfer (no InteractUsing) for reliability.
/// </summary>
public sealed partial class ChefFillFromSinkOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedSolutionContainerSystem _solutionSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _solutionSystem = sysManager.GetEntitySystem<SharedSolutionContainerSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var mixingBowl = conv.CurrentTask.MixingBowl;
        if (mixingBowl == null || !_entMan.EntityExists(mixingBowl.Value))
            return HTNOperatorStatus.Failed;

        // Find the unpoured Water need.
        var need = conv.CurrentTask.ReagentNeeds.FirstOrDefault(n => !n.Poured && n.ReagentId == "Water");
        if (need == null)
            return HTNOperatorStatus.Failed;

        // Get the sink from Target.
        if (!blackboard.TryGetValue<EntityUid>("Target", out var sink, _entMan))
            return HTNOperatorStatus.Failed;

        // Get drainable solution from sink.
        if (!_solutionSystem.TryGetDrainableSolution(sink, out var sinkSoln, out var sinkSolution))
            return HTNOperatorStatus.Failed;

        // Get target solution in mixing bowl.
        if (!_solutionSystem.TryGetSolution(mixingBowl.Value, "beaker", out var bowlSoln))
            return HTNOperatorStatus.Failed;

        // Transfer water from sink to bowl.
        var amount = FixedPoint2.New(need.Amount);
        var split = _solutionSystem.SplitSolution(sinkSoln.Value, amount);
        _solutionSystem.AddSolution(bowlSoln.Value, split);

        need.Poured = true;

        return HTNOperatorStatus.Finished;
    }
}

// ── Storage Operators ───────────────────────────────────────────────

/// <summary>
/// Gathers an extra ingredient from any available source: vendor → locker → ground.
/// Works at range like other chef operators. Marks the ExtraIngredientNeed as retrieved
/// and sets status to LoadMicrowave.
/// </summary>
public sealed partial class ChefTakeFromStorageOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedEntityStorageSystem _storageSystem = default!;
    private SharedVendingMachineSystem _vendingSystem = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedHandsSystem _handsSystem = default!;

    [DataField] public float Range = 15f;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _storageSystem = sysManager.GetEntitySystem<SharedEntityStorageSystem>();
        _vendingSystem = sysManager.GetEntitySystem<SharedVendingMachineSystem>();
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return (false, null);

        var need = conv.CurrentTask.ExtraIngredients.FirstOrDefault(n => !n.Retrieved);
        if (need == null)
            return (false, null);

        // Check that the item is available from any source.
        if (!ChefIngredientHelper.CanAcquireItem(owner, need.ItemPrototype, Range, _entMan, _lookup, _vendingSystem))
            return (false, null);

        return (true, null);
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        var need = conv.CurrentTask.ExtraIngredients.FirstOrDefault(n => !n.Retrieved);
        if (need == null)
            return HTNOperatorStatus.Failed;

        if (ChefIngredientHelper.TryAcquireItem(owner, need.ItemPrototype, Range,
            _entMan, _lookup, _xformSystem, _handsSystem, _vendingSystem, _storageSystem))
        {
            need.Retrieved = true;
            conv.CurrentTask.Status = CookTaskStatus.LoadMicrowave;
            return HTNOperatorStatus.Finished;
        }

        return HTNOperatorStatus.Failed;
    }
}

// ── Gardener Cooperation Operators ──────────────────────────────────

/// <summary>
/// Maps produce prototypes to crop names for gardener requests.
/// E.g., "WheatBushel" → "wheat" means: to get WheatBushel, ask gardener to grow wheat.
/// </summary>
public static class ChefCropMapping
{
    public static readonly Dictionary<string, string> ProduceToCrop = new()
    {
        { "WheatBushel", "wheat" },
        { "FoodTomato", "tomato" },
        { "FoodCorn", "corn" },
        { "FoodApple", "apple" },
        { "FoodCabbage", "cabbage" },
        { "FoodOnion", "onion" },
        { "FoodChiliPepper", "chili" },
        { "FoodSoybeans", "soybeans" },
    };

    /// <summary>
    /// Given a recipe's vending needs, checks if any missing item can be obtained
    /// by growing a crop and grinding. Returns the produce prototype and crop name.
    /// </summary>
    public static (string Produce, string Crop)? FindNeededCrop(CookTask task)
    {
        // Check vending needs — if flour is needed, we need WheatBushel.
        foreach (var vend in task.VendingNeeds)
        {
            if (vend.Vended)
                continue;

            // ReagentContainerFlour comes from grinding WheatBushel.
            if (vend.ItemPrototype == "ReagentContainerFlour")
                return ("WheatBushel", "wheat");
        }

        // Check extra ingredients — if any mapped produce is needed, return it.
        foreach (var extra in task.ExtraIngredients)
        {
            if (ProduceToCrop.TryGetValue(extra.ItemPrototype, out var crop))
                return (extra.ItemPrototype, crop);
        }

        return null;
    }

    /// <summary>
    /// Checks whether the chef has the equipment needed to process the given produce.
    /// For WheatBushel: needs a grinder nearby AND a beaker available (backpack/ground/vendor/locker).
    /// </summary>
    public static bool CanProcessCrop(string produce, EntityUid owner,
        IEntityManager entMan, EntityLookupSystem lookup,
        SharedVendingMachineSystem vendingSystem, InventorySystem inventorySystem,
        float range = 15f)
    {
        if (produce == "WheatBushel")
        {
            // Need a grinder.
            var ownerXform = entMan.GetComponent<TransformComponent>(owner);
            var hasGrinder = false;
            foreach (var _ in lookup.GetEntitiesInRange<Content.Shared.Kitchen.Components.ReagentGrinderComponent>(ownerXform.Coordinates, range))
            {
                hasGrinder = true;
                break;
            }
            if (!hasGrinder)
                return false;

            // Need a beaker for water (flour recipe requires Water reagent → needs a container).
            return ChefFindReagentContainerOperator.CanFindContainerForReagent(
                "Water", owner, EntityUid.Invalid, entMan, lookup, vendingSystem, inventorySystem, range);
        }

        // Unknown produce — assume no special equipment needed.
        return true;
    }
}

/// <summary>
/// Chef speaks to the gardener, asking to grow a specific crop.
/// Raises a ListenEvent on the gardener NPC with the grow request.
/// Requires: GardenerTarget in blackboard, NeededCrop on CookTask.
/// </summary>
public sealed partial class ChefRequestGardenerOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private ChatSystem _chatSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _chatSystem = sysManager.GetEntitySystem<ChatSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        if (conv.CurrentTask?.NeededCrop == null)
            return HTNOperatorStatus.Failed;

        if (!blackboard.TryGetValue<EntityUid>("GardenerTarget", out var gardener, _entMan))
            return HTNOperatorStatus.Failed;

        if (!_entMan.EntityExists(gardener))
            return HTNOperatorStatus.Failed;

        var crop = conv.CurrentTask.NeededCrop;

        // Reset confirmation flag before requesting.
        conv.GardenerConfirmed = false;

        // Speak the request aloud (for player visibility).
        _chatSystem.TrySendInGameICMessage(owner,
            $"Hey gardener, can you grow some {crop} for me?",
            InGameICChatType.Speak, hideChat: false, hideLog: false);

        // Raise ListenEvent on the gardener so their conversation system processes it.
        var listenEvent = new ListenEvent($"gardener, can you grow some {crop}", owner);
        _entMan.EventBus.RaiseLocalEvent(gardener, listenEvent);

        // Advance to waiting status.
        conv.CurrentTask.Status = CookTaskStatus.WaitForGardener;
        return HTNOperatorStatus.Finished;
    }
}

/// <summary>
/// Waits for the gardener to confirm the crop request.
/// Returns Running until GardenerConfirmed is true, then Finished.
/// On timeout (15 seconds), re-sends the request to the gardener and resets the timer.
/// Retries indefinitely until confirmation is received.
/// </summary>
public sealed partial class ChefWaitForGardenerConfirmationOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    private ChatSystem _chatSystem = default!;
    private EntityLookupSystem _lookup = default!;

    [DataField] public float Range = 15f;

    private TimeSpan _timeout;
    private bool _started;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _chatSystem = sysManager.GetEntitySystem<ChatSystem>();
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        _started = false;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv) ||
            conv.CurrentTask == null)
            return HTNOperatorStatus.Failed;

        if (!_started)
        {
            _started = true;
            _timeout = _timing.CurTime + TimeSpan.FromSeconds(15);
        }

        if (conv.GardenerConfirmed)
            return HTNOperatorStatus.Finished;

        if (_timing.CurTime > _timeout)
        {
            // Re-send the request to the gardener.
            var crop = conv.CurrentTask.NeededCrop;
            if (crop != null)
            {
                _chatSystem.TrySendInGameICMessage(owner,
                    $"Hey gardener, can you grow some {crop} for me?",
                    InGameICChatType.Speak, hideChat: false, hideLog: false);

                // Re-raise ListenEvent on nearby gardener.
                var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
                foreach (var (uid, _) in _lookup.GetEntitiesInRange<GardenerConversationComponent>(
                    ownerXform.Coordinates, Range))
                {
                    var ev = new ListenEvent($"gardener, can you grow some {crop}", owner);
                    _entMan.EventBus.RaiseLocalEvent(uid, ev);
                }
            }

            // Reset timer for next retry.
            _timeout = _timing.CurTime + TimeSpan.FromSeconds(15);
            return HTNOperatorStatus.Continuing;
        }

        return HTNOperatorStatus.Continuing;
    }
}

/// <summary>
/// Waits for the needed produce to appear in a nearby SmartFridge (chef-owned).
/// When found, picks it up and transitions to GatherVendItems to continue the recipe.
/// Times out after 60 seconds.
/// </summary>
public sealed partial class ChefWaitForGardenOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    private EntityLookupSystem _lookup = default!;
    private SharedTransformSystem _xformSystem = default!;
    private SharedHandsSystem _handsSystem = default!;
    private SharedContainerSystem _containerSystem = default!;

    [DataField] public float Range = 15f;

    private TimeSpan _timeout;
    private bool _started;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _lookup = sysManager.GetEntitySystem<EntityLookupSystem>();
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _containerSystem = sysManager.GetEntitySystem<SharedContainerSystem>();
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);
        _started = false;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entMan.TryGetComponent<ChefConversationComponent>(owner, out var conv))
            return HTNOperatorStatus.Failed;

        if (conv.CurrentTask?.NeededProduce == null)
            return HTNOperatorStatus.Failed;

        if (!_started)
        {
            _started = true;
            _timeout = _timing.CurTime + TimeSpan.FromSeconds(180);
        }

        if (_timing.CurTime > _timeout)
            return HTNOperatorStatus.Failed;

        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var neededProduce = conv.CurrentTask.NeededProduce;

        // Check all SmartFridges for the needed produce (chef-owned).
        var fridgeQuery = _entMan.EntityQueryEnumerator<SmartFridgeComponent>();
        while (fridgeQuery.MoveNext(out var fridgeUid, out _))
        {
            if (!_containerSystem.TryGetContainer(fridgeUid, "smart_fridge_inventory", out var container))
                continue;

            foreach (var contained in container.ContainedEntities)
            {
                var meta = _entMan.GetComponent<MetaDataComponent>(contained);
                if (meta.EntityPrototype?.ID != neededProduce)
                    continue;

                // Check ownership.
                if (!_entMan.TryGetComponent<ProduceOwnerComponent>(contained, out var ownerTag) || ownerTag.Owner != owner)
                    continue;

                // Found it! Remove from fridge and pick up.
                _containerSystem.Remove(contained, container);
                if (_handsSystem.TryPickupAnyHand(owner, contained, checkActionBlocker: false, animate: false))
                {
                    MarkGardenerOrderComplete(owner, conv);
                    conv.CurrentTask.Status = CookTaskStatus.GatherVendItems;
                    return HTNOperatorStatus.Finished;
                }
            }
        }

        // Also check the ground (gardener may have dropped it near the SmartFridge).
        foreach (var nearby in _lookup.GetEntitiesInRange(ownerXform.Coordinates, Range))
        {
            var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
            if (meta.EntityPrototype?.ID != neededProduce)
                continue;

            if (!_entMan.TryGetComponent<ProduceOwnerComponent>(nearby, out var ownerTag) || ownerTag.Owner != owner)
                continue;

            // Check it's on the ground (not in a container).
            if (_entMan.TryGetComponent<TransformComponent>(nearby, out var xform) && xform.ParentUid != xform.MapUid)
            {
                if (!_entMan.HasComponent<Robust.Shared.Map.Components.MapGridComponent>(xform.ParentUid))
                    continue;
            }

            if (_handsSystem.TryPickupAnyHand(owner, nearby, checkActionBlocker: false, animate: false))
            {
                MarkGardenerOrderComplete(owner, conv);
                conv.CurrentTask.Status = CookTaskStatus.GatherVendItems;
                return HTNOperatorStatus.Finished;
            }
        }

        return HTNOperatorStatus.Continuing;
    }

    /// <summary>
    /// Marks matching gardener orders as Complete so the chef can request the same crop again later.
    /// </summary>
    private void MarkGardenerOrderComplete(EntityUid owner, ChefConversationComponent conv)
    {
        if (conv.CurrentTask?.NeededCrop == null)
            return;

        var gardQuery = _entMan.EntityQueryEnumerator<GardenerConversationComponent>();
        while (gardQuery.MoveNext(out _, out var gardComp))
        {
            foreach (var order in gardComp.Orders)
            {
                if (order.Requester == owner && order.PlantName == conv.CurrentTask.NeededCrop
                    && order.Status != OrderStatus.Complete)
                {
                    order.Status = OrderStatus.Complete;
                }
            }
        }
    }
}

/// <summary>
/// Finds the kitchen zone marker and sets it as the MoveTo target.
/// Used after the chef requests crops from the gardener and needs to return to the kitchen.
/// </summary>
public sealed partial class ChefFindKitchenOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;
    private SharedTransformSystem _xformSystem = default!;

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _xformSystem = sysManager.GetEntitySystem<SharedTransformSystem>();
    }

    private (EntityUid Marker, EntityCoordinates Coords)? FindKitchen(NPCBlackboard blackboard)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        var ownerXform = _entMan.GetComponent<TransformComponent>(owner);
        var ownerPos = _xformSystem.GetWorldPosition(ownerXform);

        EntityUid? bestMarker = null;
        var bestDist = float.MaxValue;

        var query = _entMan.EntityQueryEnumerator<KitchenZoneMarkerComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var xform))
        {
            var pos = _xformSystem.GetWorldPosition(xform);
            var dist = (ownerPos - pos).LengthSquared();
            if (dist < bestDist)
            {
                bestDist = dist;
                bestMarker = uid;
            }
        }

        if (bestMarker == null)
            return null;

        var markerXform = _entMan.GetComponent<TransformComponent>(bestMarker.Value);
        return (bestMarker.Value, markerXform.Coordinates);
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(
        NPCBlackboard blackboard, CancellationToken cancelToken)
    {
        var result = FindKitchen(blackboard);
        if (result == null)
            return (false, null);

        return (true, new Dictionary<string, object>
        {
            { "Target", result.Value.Marker },
            { "TargetCoordinates", result.Value.Coords },
        });
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var result = FindKitchen(blackboard);
        if (result == null)
            return HTNOperatorStatus.Failed;

        blackboard.SetValue("Target", result.Value.Marker);
        blackboard.SetValue("TargetCoordinates", result.Value.Coords);
        return HTNOperatorStatus.Finished;
    }
}
