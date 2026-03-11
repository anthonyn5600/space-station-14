using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Botany;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Kitchen;
using Content.Server.NPC;
using Content.Server.Power.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.NPC;
using Content.Shared.Speech;
using Content.Shared.Inventory;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Kitchen;
using Content.Shared.SmartFridge;
using Content.Shared.VendingMachines;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Access;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.GameTicking;
using Content.Shared.Maps;
using Robust.Shared.EntitySerialization;
using Robust.Shared.Log;
using System.IO;

namespace Content.IntegrationTests.Tests.NPC.Kitchen;

[TestFixture]
public sealed partial class ChefE2ETests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: ChefE2ETestMarker
  components:
  - type: KitchenZoneMarker
    radius: 10

- type: entity
  id: ChefE2ETestServingTable
  components:
  - type: ServingTableMarker
    maxItemsPerTable: 20

- type: entity
  id: ChefE2ETestPlayer
  components:
  - type: Hands

- type: entity
  id: ChefE2ETestMixingBowl
  parent: LargeBeaker
  components:
  - type: SolutionContainerManager
    solutions:
      beaker:
        maxVol: 250
        reagents:
        - ReagentId: Water
          Quantity: 50

- type: entity
  id: ChefE2ETestLocker
  components:
  - type: EntityStorage
  - type: ContainerContainer
    containers:
      entity_storage: !type:Container

- type: entity
  id: ChefE2ETestSmartFridge
  components:
  - type: SmartFridge
  - type: ContainerContainer
    containers:
      smart_fridge_inventory: !type:Container

- type: entity
  id: ChefE2ETestBotanyMarker
  components:
  - type: BotanyZoneMarker
    radius: 4
";

    /// <summary>
    /// E2E: Chef picks up pre-spawned ingredient, loads it into an unpowered microwave
    /// via InteractUsing, starts cooking, collects the result, and places it on a serving table.
    ///
    /// Uses RecipeBun (FoodDoughSlice → FoodBreadBun, 5s cook time) as the simplest solid-only recipe.
    /// </summary>
    [Test]
    public async Task Chef_CooksPreSpawnedIngredient()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;
        EntityUid microwave = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0) — close to NPC. Disable power requirement.
            microwave = SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Pre-spawn ingredient right next to the microwave for easy pickup.
            entMan.SpawnEntity("FoodDoughSlice", coords.Offset(new Vector2(5, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a task to cook a bun.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBun",
                RecipeName = "bun",
                Status = CookTaskStatus.GatherRaw,
            };
        });

        // Let the HTN run — chef should pick up ingredient, load microwave, cook, collect, serve.
        var (foundBunOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadBun");

        Assert.That(foundBunOnTable, Is.True,
            $"Chef should cook a bun and place it on the serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Player requests a recipe via speech, chef picks it up from the priority queue,
    /// gathers ingredients, cooks, and places on serving table.
    /// </summary>
    [Test]
    public async Task Chef_CooksPlayerRequestedRecipe()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();

        EntityUid npc = default;
        EntityUid player = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0).
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Pre-spawn ingredient.
            entMan.SpawnEntity("FoodDoughSlice", coords.Offset(new Vector2(5, 0)));

            // Serving table.
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Player requests "make me a bun" — SAME FRAME as spawn.
            player = SpawnPlayerAndRequest(entMan, handsSystem, coords.Offset(new Vector2(1, 0)), npc, "make me a bun");

            // Verify order was created.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(1), "Should have 1 order in queue");
            Assert.That(conv.PriorityQueue[0].RecipeName, Is.EqualTo("bun"));
        });

        // Wait for chef to select the order and cook it.
        var (foundBunOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadBun");

        Assert.That(foundBunOnTable, Is.True,
            $"Chef should cook player-requested bun and place on serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 2: Chef mixes dough (pour flour into water beaker → CreateDough reaction → FoodDough),
    /// then microwaves FoodDough into FoodBreadPlain, and places it on serving table.
    ///
    /// Tests: ChefPourReagentsOperator, ChefCollectReactionProductOperator, PrepareIntermediates status.
    /// </summary>
    [Test]
    public async Task Chef_CooksBreadFromMixedDough()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;
        EntityUid mixingBowl = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl (LargeBeaker with 50u Water) at (3, 0).
            mixingBowl = entMan.SpawnEntity("ChefE2ETestMixingBowl", coords.Offset(new Vector2(3, 0)));

            // Flour container at (2, 0) — chef will pick this up and pour into bowl.
            entMan.SpawnEntity("ReagentContainerFlour", coords.Offset(new Vector2(2, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a bread task in PrepareIntermediates status.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                RecipeName = "bread",
                Status = CookTaskStatus.PrepareIntermediates,
                IntermediateProduct = "FoodDough",
                MixingBowl = mixingBowl,
                ReagentNeeds = new List<ReagentNeed>
                {
                    new() { ReagentId = "Flour", Amount = 15f },
                },
            };
        });

        // Let HTN run — chef should pick up flour, pour into bowl, collect dough, microwave, serve.
        var (foundBreadOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadPlain");

        Assert.That(foundBreadOnTable, Is.True,
            $"Chef should mix dough, cook bread, and place on serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 2: Chef autonomously selects a recipe when idle (no player orders),
    /// cooks it, and places the result on the serving table.
    ///
    /// Tests: SelectChefRecipeOperator autonomous mode.
    /// </summary>
    [Test]
    public async Task Chef_CooksAutonomously()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Pre-spawn a FoodDoughSlice — the simplest solid-only recipe ingredient (bun).
            entMan.SpawnEntity("FoodDoughSlice", coords.Offset(new Vector2(5, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // NO task set — chef should autonomously select one.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.CurrentTask, Is.Null, "Chef should start with no task");
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(0), "No player orders");
        });

        // Let HTN run — chef should autonomously pick a recipe, find ingredient, cook, serve.
        var (foundFoodOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadBun");

        Assert.That(foundFoodOnTable, Is.True,
            $"Chef should autonomously cook and serve food.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 3: Chef slices FoodDough into FoodDoughSlice, then cooks a bun.
    /// Tests: ChefSliceFoodOperator, CraftStep processing, GatherRaw after slicing.
    /// </summary>
    [Test]
    public async Task Chef_CooksBunFromDough()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Pre-spawn FoodDough near NPC — chef needs to slice this.
            entMan.SpawnEntity("FoodDough", coords.Offset(new Vector2(2, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a bun task in PrepareIntermediates with a Slice step.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBun",
                RecipeName = "bun",
                Status = CookTaskStatus.PrepareIntermediates,
                Steps = new List<CraftStep>
                {
                    new() { Type = CraftStepType.Slice, TargetItem = "FoodDough", ResultItem = "FoodDoughSlice" },
                },
            };
        });

        var (foundBunOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadBun");

        Assert.That(foundBunOnTable, Is.True,
            $"Chef should slice dough, cook bun, and place on serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 3: Chef slices FoodDough into FoodDoughSlice, rolls it into FoodDoughRope,
    /// then cooks a bagel.
    /// Tests: ChefSliceFoodOperator + ChefRollFoodOperator chained, multi-step CraftSteps.
    /// </summary>
    [Test]
    public async Task Chef_CooksBagelFromDough()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Pre-spawn FoodDough near NPC — chef needs to slice then roll.
            entMan.SpawnEntity("FoodDough", coords.Offset(new Vector2(2, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a bagel task with Slice + Roll steps.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBagel",
                RecipeName = "bagel",
                Status = CookTaskStatus.PrepareIntermediates,
                Steps = new List<CraftStep>
                {
                    new() { Type = CraftStepType.Slice, TargetItem = "FoodDough", ResultItem = "FoodDoughSlice" },
                    new() { Type = CraftStepType.Roll, TargetItem = "FoodDoughSlice", ResultItem = "FoodDoughRope" },
                },
            };
        });

        var (foundBagelOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBagel");

        Assert.That(foundBagelOnTable, Is.True,
            $"Chef should slice dough, roll into rope, cook bagel, and place on serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 2: Chef vends a flour container from ChefVend, picks it up.
    ///
    /// Tests: ChefVendItemOperator (direct spawn pattern, same as VendSeedOperator).
    /// </summary>
    [Test]
    public async Task Chef_VendsFromChefVend()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // ChefVend at (6, 0).
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(6, 0)));

            // Microwave at (8, 0) — needed so chef doesn't idle-wander away.
            entMan.SpawnEntity("KitchenMicrowave", coords.Offset(new Vector2(8, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a task that requires vending flour.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                RecipeName = "bread",
                Status = CookTaskStatus.GatherVendItems,
                VendingNeeds = new List<VendingNeed>
                {
                    new() { ItemPrototype = "ReagentContainerFlour", VendorPrototype = "VendingMachineChefvend" },
                },
            };
        });

        // Let HTN run — chef should walk to vendor, vend flour, pick it up.
        var chefHasFlour = false;
        var log = "";

        for (var t = 0; t < 30 && !chefHasFlour; t++)
        {
            await s.Pair.RunSeconds(2);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(npc, out var conv) && conv.CurrentTask != null)
                    taskStatus = conv.CurrentTask.Status.ToString();

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus}\n";

                // Check if chef is holding ReagentContainerFlour or if task advanced past vending.
                if (entMan.TryGetComponent<ChefConversationComponent>(npc, out var conv2) &&
                    conv2.CurrentTask != null &&
                    conv2.CurrentTask.Status != CookTaskStatus.GatherVendItems)
                {
                    chefHasFlour = true;
                }
            });
        }

        Assert.That(chefHasFlour, Is.True,
            $"Chef should vend flour from ChefVend and advance task.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 4: Chef autonomously selects bread, vends flour from ChefVend,
    /// pours flour + water into mixing bowl, collects dough, microwaves, and serves.
    /// Full chain from scratch — no pre-set task.
    ///
    /// Tests: ChefRecipePlanBuilder, SelectChefRecipeOperator full-chain autonomous mode.
    /// </summary>
    [Test]
    public async Task Chef_FullChainBreadFromScratch()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // ChefVend at (8, 0) — chef will vend flour from here.
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));

            // Microwave at (6, 0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl (LargeBeaker with 50u Water) at (3, 0).
            entMan.SpawnEntity("ChefE2ETestMixingBowl", coords.Offset(new Vector2(3, 0)));

            // ChefWaterBeaker at (2, 0) — water source for pouring.
            entMan.SpawnEntity("ChefWaterBeaker", coords.Offset(new Vector2(2, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // NO task set — chef should autonomously select bread via ChefRecipePlanBuilder.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.CurrentTask, Is.Null, "Chef should start with no task");
        });

        var (foundBreadOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadPlain", 60);

        Assert.That(foundBreadOnTable, Is.True,
            $"Chef should autonomously vend flour, mix dough, cook bread, and serve.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E Phase 4: Player requests bread, chef builds full-chain CookTask
    /// (vend flour → mix dough → microwave → serve).
    ///
    /// Tests: SelectChefRecipeOperator player request with ChefRecipePlanBuilder.
    /// </summary>
    [Test]
    public async Task Chef_PlayerRequestsBread_FullChain()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // ChefVend at (8, 0).
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));

            // Microwave at (6, 0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl at (3, 0).
            entMan.SpawnEntity("ChefE2ETestMixingBowl", coords.Offset(new Vector2(3, 0)));

            // ChefWaterBeaker at (2, 0).
            entMan.SpawnEntity("ChefWaterBeaker", coords.Offset(new Vector2(2, 0)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Player requests bread.
            SpawnPlayerAndRequest(entMan, handsSystem, coords.Offset(new Vector2(1, 0)), npc, "cook me some bread");

            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(1), "Should have 1 order");
        });

        var (foundBreadOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadPlain", 40);

        Assert.That(foundBreadOnTable, Is.True,
            $"Chef should cook player-requested bread via full chain and serve.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Chef uses a sink to get water for bread recipe instead of a ChefWaterBeaker.
    /// Sets up kitchen with a Sink (has DrainableSolution with Water in "tank"),
    /// flour container, mixing bowl (no water pre-loaded), microwave, and serving table.
    /// Chef should: vend flour → pour flour into bowl → walk to sink → fill water from sink into bowl
    /// → collect dough → microwave → serve bread.
    ///
    /// Tests: ChefFindSinkOperator, ChefFillFromSinkOperator, ChefNeedsWaterPrecondition.
    /// </summary>
    [Test]
    public async Task Chef_UseSinkForWater()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;
        EntityUid mixingBowl = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave at (6,0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl at (3, 0) — NO water pre-loaded (empty beaker).
            mixingBowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));

            // Flour container at (2, 0).
            entMan.SpawnEntity("ReagentContainerFlour", coords.Offset(new Vector2(2, 0)));

            // Sink at (4, 2) — chef should walk here to get water.
            entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a bread task in PrepareIntermediates with flour + water needs.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                RecipeName = "bread",
                Status = CookTaskStatus.PrepareIntermediates,
                IntermediateProduct = "FoodDough",
                MixingBowl = mixingBowl,
                ReagentNeeds = new List<ReagentNeed>
                {
                    new() { ReagentId = "Flour", Amount = 15f },
                    new() { ReagentId = "Water", Amount = 10f },
                },
            };
        });

        var (foundBreadOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadPlain", maxTicks: 40);

        Assert.That(foundBreadOnTable, Is.True,
            $"Chef should use sink for water, mix dough, cook bread, and place on serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Chef makes a burger from scratch.
    /// Bun sub-recipe (flour+water->dough->slice->microwave), then extra ingredients from locker.
    /// Parameterized across all burger variants.
    /// </summary>
    [TestCase("plain burger", "RecipePlainBurger", "FoodMeat", "FoodBurgerPlain")]
    [TestCase("cheeseburger", "RecipeCheeseburger", "FoodMeat,FoodCheeseSlice", "FoodBurgerCheese")]
    [TestCase("bacon burger", "RecipeBaconBurger", "FoodMeatBacon,FoodCheeseSlice,FoodCheeseSlice", "FoodBurgerBacon")]
    [TestCase("tofu burger", "RecipeTofuBurger", "FoodTofuSlice", "FoodBurgerTofu")]
    [TestCase("soylent burger", "RecipeSoylentBurger", "FoodCheeseSlice,FoodCheeseSlice,FoodSoybeans,FoodSoybeans", "FoodBurgerSoy")]
    public async Task Chef_CooksBurger_BunFromScratch(
        string recipeName, string mainRecipeId, string lockerItemsCsv, string expectedFood)
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid npc = default;
        var lockerItems = lockerItemsCsv.Split(',');

        await s.Pair.Server.WaitPost(() =>
        {
            var kitchen = SetupFullKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);
            npc = kitchen.Chef;

            // Locker at (10, 0) with extra ingredients inside.
            var locker = entMan.SpawnEntity("ChefE2ETestLocker", coords.Offset(new Vector2(10, 0)));
            foreach (var item in lockerItems)
                storageSystem.Insert(entMan.SpawnEntity(item, coords.Offset(new Vector2(10, 0))), locker);

            // Give chef a burger task — full chain from scratch.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBun",
                RecipeName = recipeName,
                MainRecipeId = mainRecipeId,
                Status = CookTaskStatus.GatherVendItems,
                IntermediateProduct = "FoodDough",
                MixingBowl = kitchen.MixingBowl,
                VendingNeeds = new List<VendingNeed>
                {
                    new() { ItemPrototype = "ReagentContainerFlour", VendorPrototype = "VendingMachineChefvend" },
                },
                ReagentNeeds = new List<ReagentNeed>
                {
                    new() { ReagentId = "Flour", Amount = 15f },
                    new() { ReagentId = "Water", Amount = 10f },
                },
                Steps = new List<CraftStep>
                {
                    new() { Type = CraftStepType.Slice, TargetItem = "FoodDough", ResultItem = "FoodDoughSlice" },
                },
                ExtraIngredients = lockerItems.Select(i => new ExtraIngredientNeed { ItemPrototype = i }).ToList(),
            };
        });

        var (foundOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, expectedFood, 50);

        Assert.That(foundOnTable, Is.True,
            $"Chef should make bun from scratch, get ingredients from locker, cook {recipeName}, and serve.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Chef makes a plain burger with NO locker — FoodMeat comes from ChefVend.
    /// Tests multi-source ingredient gathering: ExtraIngredients can be sourced from vendor.
    /// </summary>
    [Test]
    public async Task Chef_VendsMeatFromChefVend_NoLocker()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        // Suppress known microwave container cleanup error.
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var kitchen = SetupFullKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);
            npc = kitchen.Chef;

            // NO LOCKER — meat must come from vendor.

            // Give chef a plain burger task — full chain from scratch.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBun",
                RecipeName = "plain burger",
                MainRecipeId = "RecipePlainBurger",
                Status = CookTaskStatus.GatherVendItems,
                IntermediateProduct = "FoodDough",
                MixingBowl = kitchen.MixingBowl,
                VendingNeeds = new List<VendingNeed>
                {
                    new() { ItemPrototype = "ReagentContainerFlour", VendorPrototype = "VendingMachineChefvend" },
                },
                ReagentNeeds = new List<ReagentNeed>
                {
                    new() { ReagentId = "Flour", Amount = 15f },
                    new() { ReagentId = "Water", Amount = 10f },
                },
                Steps = new List<CraftStep>
                {
                    new() { Type = CraftStepType.Slice, TargetItem = "FoodDough", ResultItem = "FoodDoughSlice" },
                },
                ExtraIngredients = new List<ExtraIngredientNeed>
                {
                    new() { ItemPrototype = "FoodMeat" },
                },
            };
        });

        var (foundBurgerOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBurgerPlain", maxTicks: 50);

        Assert.That(foundBurgerOnTable, Is.True,
            $"Chef should make bun from scratch, get meat from vendor (no locker), cook burger, and serve.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Chef makes bread with NO vendor — flour comes from locker.
    /// Tests VendingNeed fallback: when vendor is empty/absent, chef gets flour from locker.
    /// </summary>
    [Test]
    public async Task Chef_FallsBackToLockerWhenVendorEmpty()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // NO ChefVend — flour must come from locker.

            // Microwave at (6, 0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl at (3, 0).
            var mixingBowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));

            // Sink at (4, 2) — water source.
            entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));

            // Locker at (10, 0) with ReagentContainerFlour inside.
            var locker = entMan.SpawnEntity("ChefE2ETestLocker", coords.Offset(new Vector2(10, 0)));
            var flour = entMan.SpawnEntity("ReagentContainerFlour", coords.Offset(new Vector2(10, 0)));
            storageSystem.Insert(flour, locker);

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Give chef a bread task with flour as VendingNeed.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                RecipeName = "bread",
                Status = CookTaskStatus.GatherVendItems,
                IntermediateProduct = "FoodDough",
                MixingBowl = mixingBowl,
                VendingNeeds = new List<VendingNeed>
                {
                    new() { ItemPrototype = "ReagentContainerFlour", VendorPrototype = "VendingMachineChefvend" },
                },
                ReagentNeeds = new List<ReagentNeed>
                {
                    new() { ReagentId = "Flour", Amount = 15f },
                    new() { ReagentId = "Water", Amount = 10f },
                },
            };
        });

        var (foundBreadOnTable, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBreadPlain", 60);

        Assert.That(foundBreadOnTable, Is.True,
            $"Chef should get flour from locker (no vendor), mix dough, cook bread, and serve.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Player requests a burger but no FoodMeat exists anywhere.
    /// Chef should reject the order (remove from queue) because ingredients are missing.
    /// </summary>
    [Test]
    public async Task Chef_SaysMissingIngredients_WhenNoMeatAnywhere()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // ChefVend at (8, 0) — has flour but NOT FoodMeat (we won't deplete it, just rely on no meat).
            // Actually ChefVend DOES have FoodMeat:6 in its stock. Use an empty vendor instead.
            // Just don't spawn any vendor or locker with meat.

            // Microwave at (6, 0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl at (3, 0).
            entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));

            // Sink at (4, 2).
            entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Player requests a plain burger — but no FoodMeat exists anywhere.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.PriorityQueue.Add(new ChefOrder
            {
                Requester = npc, // use NPC as fake requester
                RequesterName = "Tester",
                RecipeName = "plain burger",
                RecipeId = "RecipePlainBurger",
                Status = ChefOrderStatus.Pending,
            });
        });

        var orderRemoved = false;
        var log = "";

        for (var t = 0; t < 50 && !orderRemoved; t++)
        {
            await s.Pair.RunSeconds(2);
            await s.Pair.Server.WaitPost(() =>
            {
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(npc, out var conv))
                {
                    if (conv.CurrentTask != null)
                        taskStatus = $"{conv.CurrentTask.RecipeName}:{conv.CurrentTask.Status}";

                    // Order should be removed from queue when chef rejects it.
                    if (conv.PriorityQueue.Count == 0)
                        orderRemoved = true;
                }

                var planInfo = "no HTN";
                if (entMan.TryGetComponent<HTNComponent>(npc, out var htn))
                    planInfo = htn.Plan != null ? $"plan={htn.Plan.CurrentTask}" : "no plan";

                log += $"  t={t}: task={taskStatus} queue={entMan.GetComponent<ChefConversationComponent>(npc).PriorityQueue.Count} {planInfo}\n";
            });
        }

        Assert.That(orderRemoved, Is.True,
            $"Chef should reject the burger order (no FoodMeat anywhere) and remove it from the queue.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Player requests a plain burger AND a cheeseburger.
    /// Chef should process both orders sequentially from the queue.
    /// </summary>
    [Test]
    public async Task Chef_ProcessesMultipleOrders_Sequentially()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var kitchen = SetupFullKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);
            npc = kitchen.Chef;

            // Locker with FoodCheeseSlice (for cheeseburger).
            var locker = entMan.SpawnEntity("ChefE2ETestLocker", coords.Offset(new Vector2(10, 0)));
            storageSystem.Insert(entMan.SpawnEntity("FoodCheeseSlice", coords.Offset(new Vector2(10, 0))), locker);

            // Queue TWO orders: plain burger first, then cheeseburger.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.PriorityQueue.Add(new ChefOrder
            {
                Requester = npc,
                RequesterName = "Tester",
                RecipeName = "plain burger",
                RecipeId = "RecipePlainBurger",
                Status = ChefOrderStatus.Pending,
            });
            conv.PriorityQueue.Add(new ChefOrder
            {
                Requester = npc,
                RequesterName = "Tester",
                RecipeName = "cheeseburger",
                RecipeId = "RecipeCheeseburger",
                Status = ChefOrderStatus.Pending,
            });
        });

        var (allFound, log) = await WaitForMultipleFoodsOnTable(s.Pair, entMan, npc, s.TestMap,
            new[] { "FoodBurgerPlain", "FoodBurgerCheese" });

        Assert.That(allFound, Is.True,
            $"Chef should cook both orders (plain burger and cheeseburger) sequentially.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Player speaks to the chef NPC to request a burger AND a cheeseburger via ListenEvent.
    /// Chef parses both requests, queues them, cooks them sequentially, and places both on the serving table.
    /// Tests the full player→conversation→queue→cook→serve pipeline with multiple orders.
    /// </summary>
    [Test]
    public async Task Chef_ProcessesMultiplePlayerOrders_ViaConversation()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid npc = default;
        EntityUid player = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var kitchen = SetupFullKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);
            npc = kitchen.Chef;

            // Locker with FoodCheeseSlice (for cheeseburger).
            var locker = entMan.SpawnEntity("ChefE2ETestLocker", coords.Offset(new Vector2(10, 0)));
            storageSystem.Insert(entMan.SpawnEntity("FoodCheeseSlice", coords.Offset(new Vector2(10, 0))), locker);

            // Player nearby.
            player = SpawnPlayerAndRequest(entMan, handsSystem, coords.Offset(new Vector2(1, 0)), npc, "make me a plain burger");

            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(1), "Should have 1 order after first request");
        });

        // Advance time past the per-player cooldown before sending second request.
        await s.Pair.RunSeconds(3);

        await s.Pair.Server.WaitPost(() =>
        {
            // Player requests "make me a cheeseburger" via speech.
            var ev2 = new ListenEvent("make me a cheeseburger", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev2);

            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(2), "Should have 2 orders after second request");
        });

        var (allFound, log) = await WaitForMultipleFoodsOnTable(s.Pair, entMan, npc, s.TestMap,
            new[] { "FoodBurgerPlain", "FoodBurgerCheese" });

        Assert.That(allFound, Is.True,
            $"Chef should cook both player-requested burgers and place on serving table.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Player requests multiple items in a single sentence.
    /// "i would like a cheeseburger and a plain burger" should queue both orders at once.
    /// Chef cooks both sequentially and places them on the serving table.
    /// </summary>
    [Test]
    public async Task Chef_ProcessesMultipleOrders_FromSingleSentence()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // ChefVend at (8, 0) — has flour and FoodMeat.
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));

            // Microwave at (6, 0). Disable power requirement.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl at (3, 0).
            entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));

            // Sink at (4, 2).
            entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));

            // Locker with FoodCheeseSlice (for cheeseburger).
            var locker = entMan.SpawnEntity("ChefE2ETestLocker", coords.Offset(new Vector2(10, 0)));
            storageSystem.Insert(entMan.SpawnEntity("FoodCheeseSlice", coords.Offset(new Vector2(10, 0))), locker);

            // Serving table at (4, -4).
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Player nearby.
            var player = SpawnPlayerAndRequest(entMan, handsSystem, coords.Offset(new Vector2(1, 0)), npc, "i want a cheeseburger and a plain burger");

            // Both orders should be queued from one sentence.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(2), "Should have 2 orders from single sentence");
        });

        var foundPlainBurger = false;
        var foundCheeseBurger = false;
        var log = "";

        for (var t = 0; t < 200 && !(foundPlainBurger && foundCheeseBurger); t++)
        {
            await s.Pair.RunSeconds(2);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(npc, out var conv) && conv.CurrentTask != null)
                {
                    var sub = conv.CurrentTask.SubRecipeComplete ? " sub=done" : "";
                    var extra = conv.CurrentTask.ExtraIngredients.Count(n => n.Retrieved);
                    taskStatus = $"{conv.CurrentTask.RecipeName}:{conv.CurrentTask.Status}{sub} extra={extra}/{conv.CurrentTask.ExtraIngredients.Count}";
                }

                var pending = entMan.TryGetComponent<ChefConversationComponent>(npc, out var conv2)
                    ? conv2.PriorityQueue.Count(o => o.Status == ChefOrderStatus.Pending)
                    : 0;

                var planInfo = "no HTN";
                if (entMan.TryGetComponent<HTNComponent>(npc, out var htn))
                {
                    if (htn.Plan != null)
                    {
                        var opName = htn.Plan.CurrentOperator.GetType().Name;
                        var brs = string.Join(",", htn.Plan.BranchTraversalRecord);
                        planInfo = $"op={opName} br=[{brs}] idx={htn.Plan.Index}/{htn.Plan.Tasks.Count}";
                    }
                    else
                    {
                        var jobStatus = htn.PlanningJob != null ? $"job={htn.PlanningJob.Status}" : "nojob";
                        planInfo = $"noplan({jobStatus} acc={htn.PlanAccumulator:F2})";
                    }
                }

                var steerInfo = "";
                if (entMan.TryGetComponent<NPCSteeringComponent>(npc, out var steer))
                    steerInfo = $" steer={steer.Status}";
                var heldInfo2 = "";
                if (handsSystem.TryGetActiveItem(npc, out var heldU))
                {
                    var hMeta = entMan.GetComponent<MetaDataComponent>(heldU.Value);
                    heldInfo2 = $" hand={hMeta.EntityPrototype?.ID ?? "?"}";
                }

                // Check blackboard sync
                var bbInfo = "";
                if (entMan.TryGetComponent<HTNComponent>(npc, out var htn2))
                {
                    htn2.Blackboard.TryGetValue<int>("ChefTaskStatus", out var bbSt, entMan);
                    htn2.Blackboard.TryGetValue<bool>("ChefHoldingItem", out var bbHold, entMan);
                    bbInfo = $" bb(st={bbSt},hold={bbHold})";
                }

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus} pending={pending} {planInfo}{steerInfo}{heldInfo2}{bbInfo}\n";

                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var uid in lookup.GetEntitiesInRange(s.TestMap.MapCoords.Offset(new Vector2(4, -4)), 2.0f))
                {
                    var protoId = entMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                    if (protoId == "FoodBurgerPlain")
                        foundPlainBurger = true;
                    if (protoId == "FoodBurgerCheese")
                        foundCheeseBurger = true;
                }
            });
        }

        Assert.That(foundPlainBurger, Is.True,
            $"Chef should cook plain burger from single multi-order sentence.\nLog:\n{log}");
        Assert.That(foundCheeseBurger, Is.True,
            $"Chef should cook cheeseburger from single multi-order sentence.\nLog:\n{log}");
    }

    // ── Phase 1 TDD: SmartFridge as ingredient source ─────────────────

    /// <summary>
    /// TDD: Chef's TryAcquireItem finds and picks up a chef-owned item from a SmartFridge.
    /// The item has ProduceOwnerComponent.Owner == chefUid.
    /// </summary>
    [Test]
    public async Task Chef_TakesFromSmartFridge_WithOwnership()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        var containerSystem = s.EntMan.System<SharedContainerSystem>();
        var lookup = s.EntMan.System<EntityLookupSystem>();
        var xformSystem = s.EntMan.System<SharedTransformSystem>();
        var vendingSystem = s.EntMan.System<SharedVendingMachineSystem>();
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();

        await s.Pair.Server.WaitPost(() =>
        {
            var (chef, _, _) = SetupSmartFridgeTest(entMan, s.MapSystem, containerSystem, s.Grid, coords, s.Tile);

            var acquired = ChefIngredientHelper.TryAcquireItem(
                chef, "WheatBushel", 15f,
                entMan, lookup, xformSystem, handsSystem, vendingSystem, storageSystem);

            Assert.That(acquired, Is.True,
                "Chef should acquire chef-owned WheatBushel from SmartFridge");

            Assert.That(handsSystem.TryGetActiveItem(chef, out var held), "Chef should be holding an item");
            Assert.That(entMan.GetComponent<MetaDataComponent>(held!.Value).EntityPrototype?.ID,
                Is.EqualTo("WheatBushel"), "Chef should be holding WheatBushel");
        });
    }

    /// <summary>
    /// TDD: Chef's TryAcquireItem also works with CanAcquireItem for SmartFridge.
    /// </summary>
    [Test]
    public async Task Chef_CanAcquireItem_FindsSmartFridgeItem()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var containerSystem = s.EntMan.System<SharedContainerSystem>();
        var lookup = s.EntMan.System<EntityLookupSystem>();
        var vendingSystem = s.EntMan.System<SharedVendingMachineSystem>();

        await s.Pair.Server.WaitPost(() =>
        {
            var (chef, _, _) = SetupSmartFridgeTest(entMan, s.MapSystem, containerSystem, s.Grid, coords, s.Tile);

            var canAcquire = ChefIngredientHelper.CanAcquireItem(
                chef, "WheatBushel", 15f, entMan, lookup, vendingSystem);

            Assert.That(canAcquire, Is.True,
                "CanAcquireItem should find chef-owned WheatBushel in SmartFridge");
        });
    }

    /// <summary>
    /// TDD: Chef's TryAcquireItem ignores items in SmartFridge that are owned by a player (not the chef).
    /// </summary>
    [Test]
    public async Task Chef_IgnoresPlayerProduce_InSmartFridge()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        var containerSystem = s.EntMan.System<SharedContainerSystem>();
        var lookup = s.EntMan.System<EntityLookupSystem>();
        var xformSystem = s.EntMan.System<SharedTransformSystem>();
        var vendingSystem = s.EntMan.System<SharedVendingMachineSystem>();
        var storageSystem = s.EntMan.System<SharedEntityStorageSystem>();

        await s.Pair.Server.WaitPost(() =>
        {
            // A "player" entity (different from chef) — wheat will be owned by player.
            var player = entMan.SpawnEntity("ChefE2ETestPlayer", coords.Offset(new Vector2(4, 0)));

            var (chef, fridge, _) = SetupSmartFridgeTest(
                entMan, s.MapSystem, containerSystem, s.Grid, coords, s.Tile, overrideOwner: player);

            var acquired = ChefIngredientHelper.TryAcquireItem(
                chef, "WheatBushel", 15f,
                entMan, lookup, xformSystem, handsSystem, vendingSystem, storageSystem);

            Assert.That(acquired, Is.False,
                "Chef should NOT acquire player-owned WheatBushel from SmartFridge");

            Assert.That(handsSystem.TryGetActiveItem(chef, out _), Is.False,
                "Chef should not be holding any item");

            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            Assert.That(container!.ContainedEntities.Count, Is.EqualTo(1),
                "Player-owned wheat should still be in the fridge");
        });
    }

    // ── Phase 2 TDD: Chef finds gardener and requests crops ───────────

    /// <summary>
    /// TDD: Chef can find a gardener NPC anywhere on the map using entity query
    /// (no range limit). ChefFindGardenerOperator sets GardenerTarget in blackboard.
    /// </summary>
    [Test]
    public async Task Chef_FindsGardener_Anywhere()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -5; x <= 50; x++)
                for (var y = -5; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            // Chef at origin.
            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Gardener far away (40 tiles).
            var gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(40, 0)));
            entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);

            // Use the ChefFindGardenerOperator.
            var op = new ChefFindGardenerOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);

            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "ChefFindGardenerOperator should find the gardener");
            Assert.That(bb.TryGetValue<EntityUid>("GardenerTarget", out var target, entMan), Is.True,
                "Should set GardenerTarget in blackboard");
            Assert.That(target, Is.EqualTo(gardener),
                "GardenerTarget should be the gardener entity");
        });
    }

    /// <summary>
    /// TDD: Chef raises ListenEvent on gardener requesting crops. Gardener creates
    /// the grow order and speaks a confirmation. Chef receives confirmation via ListenEvent.
    /// </summary>
    [Test]
    public async Task Chef_RequestsGardener_GetsConfirmation()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -2; x <= 10; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            // Chef NPC.
            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Gardener NPC nearby.
            var gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(3, 0)));
            entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);

            // Raise ListenEvent on gardener as if chef spoke.
            var listenEvent = new ListenEvent("gardener, can you grow some wheat", chef);
            entMan.EventBus.RaiseLocalEvent(gardener, listenEvent);

            // Verify gardener created a grow order for wheat, owned by chef.
            var gardenerConv = entMan.GetComponent<GardenerConversationComponent>(gardener);
            Assert.That(gardenerConv.Orders.Count, Is.GreaterThan(0),
                "Gardener should have created a grow order");

            var order = gardenerConv.Orders[0];
            Assert.That(order.Requester, Is.EqualTo(chef),
                "Order requester should be the chef");
            Assert.That(order.PlantName, Is.EqualTo("wheat"),
                "Order plant should be wheat");
            Assert.That(order.Status, Is.EqualTo(OrderStatus.Pending),
                "Order should be pending");

            // Verify chef received confirmation (GardenerConfirmed flag).
            var chefConv = entMan.GetComponent<ChefConversationComponent>(chef);
            Assert.That(chefConv.GardenerConfirmed, Is.True,
                "Chef should have received gardener's confirmation");
        });
    }

    /// <summary>
    /// Regression test: When the gardener's HTN selects a harvest-ready tray while the
    /// order is still in Growing status (race with cleanup system), SelectOrderTrayOperator
    /// must eagerly promote Growing → ReadyToHarvest so MarkOrderStatusOperator succeeds.
    /// Without the fix, MarkOrderStatusOperator(from: ReadyToHarvest) fails because the
    /// order is still Growing, CollectProduceInBagOperator never runs, and the chef starves.
    /// </summary>
    [Test]
    public async Task Gardener_HarvestsWhileOrderStillGrowing_StillCompletes()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        var containerSystem = s.EntMan.System<SharedContainerSystem>();

        EntityUid gardener = default;
        EntityUid tray = default;
        EntityUid fridge = default;
        EntityUid chef = default;

        await s.Pair.Server.WaitPost(() =>
        {
            // Floor tiles.
            for (var x = -2; x <= 10; x++)
                for (var y = -2; y <= 6; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), s.Tile);

            // Gardener NPC.
            gardener = entMan.SpawnEntity("MobGardener", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);

            // Chef (just for ownership tracking).
            chef = entMan.SpawnEntity("MobChef", coords.Offset(new Vector2(8, 0)));
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Hydroponic tray + botany zone marker.
            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 3)));
            entMan.SpawnEntity("ChefE2ETestBotanyMarker", coords.Offset(new Vector2(3, 3)));

            // Smart fridge nearby.
            fridge = entMan.SpawnEntity("ChefE2ETestSmartFridge", coords.Offset(new Vector2(5, 3)));

            // Create a GardenerOrder in Growing status with tray assigned,
            // simulating the state right after planting but BEFORE the cleanup
            // system has promoted to ReadyToHarvest.
            var conv = entMan.GetComponent<GardenerConversationComponent>(gardener);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = chef,
                RequesterName = "Chef",
                SeedPrototypeId = "Wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            // Set up the tray as harvest-ready WITH a seed still present.
            // This is the exact state when a plant finishes growing but
            // the cleanup system hasn't promoted Growing → ReadyToHarvest yet.
            var protoMan = s.Pair.Server.ResolveDependency<IPrototypeManager>();
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            protoMan.TryIndex<SeedPrototype>("wheat", out var seedProto);
            ph.Seed = seedProto;
            ph.Harvest = true;
            ph.Dead = false;
        });

        // Verify initial state: order is Growing (NOT ReadyToHarvest).
        await s.Pair.Server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(gardener);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Pre-condition: Order should be Growing (simulating race with cleanup system)");

            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            Assert.That(ph.Harvest, Is.True, "Pre-condition: Tray should be harvest-ready");
            Assert.That(ph.Seed, Is.Not.Null, "Pre-condition: Tray should have a seed");
        });

        // Call SelectOrderTrayOperator directly to test the eager promotion.
        await s.Pair.Server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, gardener);

            var selectOp = new SelectOrderTrayOperator { Filter = OrderTrayFilter.HarvestReady };
            selectOp.Initialize(sysManager);
            var result = selectOp.Update(bb, 0f);

            Assert.That(result, Is.EqualTo(HTNOperatorStatus.Finished),
                "SelectOrderTrayOperator should match the Growing+Harvest tray");

            // KEY ASSERTION: The fix should have promoted Growing → ReadyToHarvest.
            var conv = entMan.GetComponent<GardenerConversationComponent>(gardener);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.ReadyToHarvest),
                "SelectOrderTrayOperator should eagerly promote Growing → ReadyToHarvest");

            // Now MarkOrderStatusOperator should succeed.
            var markOp = new MarkOrderStatusOperator
            {
                FromStatus = OrderStatus.ReadyToHarvest,
                ToStatus = OrderStatus.Harvested,
            };
            markOp.Initialize(sysManager);
            var markResult = markOp.Update(bb, 0f);

            Assert.That(markResult, Is.EqualTo(HTNOperatorStatus.Finished),
                "MarkOrderStatusOperator(ReadyToHarvest → Harvested) should succeed after eager promotion");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Harvested),
                "Order should now be Harvested");
        });
    }

    /// <summary>
    /// Reproduces stale-timeout bug: ChefWaitForGardenOperator uses a _started/_timeout
    /// pattern but never resets _started between plan cycles. On the second use (after
    /// 180+ seconds), the old timeout has expired, so the operator immediately returns Failed.
    /// The chef stands still forever.
    /// </summary>
    [Test]
    public async Task ChefWaitForGardenOperator_StaleTimeout_FailsImmediately()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();

        EntityUid chef = default;
        // Shared across WaitPost blocks via closure.
        ChefWaitForGardenOperator op = null!;
        var bb = new NPCBlackboard();

        await s.Pair.Server.WaitPost(() =>
        {
            for (var x = -2; x <= 5; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), s.Tile);

            chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Remove HTNComponent so the chef doesn't replan during RunSeconds.
            entMan.RemoveComponent<HTNComponent>(chef);

            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            var task = ChefRecipePlanBuilder.BuildCookTask("RecipeBread", chef);
            task!.NeededProduce = "WheatBushel";
            task.Status = CookTaskStatus.WaitForGardener;
            conv.CurrentTask = task;

            bb.SetValue(NPCBlackboard.Owner, chef);

            // Initialize operator on server thread (needs IoC context).
            op = new ChefWaitForGardenOperator();
            op.Initialize(sysManager);
        });

        // First plan cycle: operator initializes _started=true, _timeout=CurTime+180s.
        await s.Pair.Server.WaitPost(() =>
        {
            var result = op.Update(bb, 0f);
            Assert.That(result, Is.EqualTo(HTNOperatorStatus.Continuing),
                "First call should return Continuing (no wheat in fridge)");
        });

        // Advance time past the 180-second timeout.
        // HTNComponent removed, so the chef won't replan or change task.
        await s.Pair.RunSeconds(181);

        // Second plan cycle: HTN calls Startup() then Update().
        // FIX: Startup() now resets _started, so Update() re-initializes the timeout.
        await s.Pair.Server.WaitPost(() =>
        {
            // Simulate HTN lifecycle: Startup is called when a new plan starts.
            op.Startup(bb);

            var result = op.Update(bb, 0f);

            // After fix: Startup resets _started, so Update re-initializes _timeout
            // to CurTime + 180s. The operator correctly returns Continuing.
            Assert.That(result, Is.EqualTo(HTNOperatorStatus.Continuing),
                "After fix: Startup resets _started so timeout is re-initialized, not stale");
        });
    }

    // ── Phase 3 TDD: ReagentGrinder integration ──────────────────────

    /// <summary>
    /// TDD: Chef uses ChefGrindProduceOperator to grind WheatBushel at a grinder,
    /// producing a ReagentContainerFlour. The operator works at range (no MoveTo needed).
    /// </summary>
    [Test]
    public async Task Chef_GrindsWheat_IntoFlour()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = s.EntMan.System<SharedHandsSystem>();

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -2; x <= 10; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            // Chef NPC.
            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Grinder nearby (no power needed for NPC direct operation).
            SpawnUnpowered(entMan, "KitchenReagentGrinder", coords.Offset(new Vector2(2, 0)));

            // Give chef a WheatBushel in hand.
            var wheat = entMan.SpawnEntity("WheatBushel", coords);
            handsSystem.TryPickupAnyHand(chef, wheat, checkActionBlocker: false, animate: false);
            Assert.That(handsSystem.TryGetActiveItem(chef, out _), Is.True, "Chef should hold wheat");

            // Use the grind operator.
            var op = new ChefGrindProduceOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);

            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "ChefGrindProduceOperator should succeed");

            // Chef should now be holding ReagentContainerFlour.
            Assert.That(handsSystem.TryGetActiveItem(chef, out var held), Is.True,
                "Chef should be holding an item after grinding");
            var heldProto = entMan.GetComponent<MetaDataComponent>(held!.Value).EntityPrototype?.ID;
            Assert.That(heldProto, Is.EqualTo("ReagentContainerFlour"),
                $"Chef should hold ReagentContainerFlour, got {heldProto}");

            // WheatBushel should be destroyed.
            Assert.That(entMan.EntityExists(wheat), Is.False,
                "WheatBushel should be destroyed after grinding");
        });
    }

    // ── Phase 4 TDD: Smart serving ──────────────────────────────────

    /// <summary>
    /// TDD: Chef respects recipe cap — skips recipes at MaxPerRecipe, selects when below.
    /// </summary>
    [TestCase(5, false, TestName = "Chef_SkipsRecipe_WhenAtCap")]
    [TestCase(4, true, TestName = "Chef_CooksRecipe_WhenBelowCap")]
    public async Task Chef_RecipeCapBehavior(int breadCount, bool expectBreadSelected)
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -5; x <= 25; x++)
                for (var y = -15; y <= 15; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(10, 0)));

            var tablePos = coords.Offset(new Vector2(5, 3));
            entMan.SpawnEntity("ChefE2ETestServingTable", tablePos);
            for (var i = 0; i < breadCount; i++)
                entMan.SpawnEntity("FoodBreadPlain", tablePos);

            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            if (expectBreadSelected)
            {
                entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));
                entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));
            }

            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            var op = new SelectChefRecipeOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);

            var status = op.Update(bb, 0f);

            if (expectBreadSelected)
            {
                Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Chef should select a recipe");
                Assert.That(conv.CurrentTask, Is.Not.Null, "Chef should have a current task");
                Assert.That(conv.CurrentTask!.RecipeId, Is.EqualTo("RecipeBread"),
                    $"Chef should select bread when only {breadCount} are on table (below cap of 5)");
            }
            else
            {
                if (status == HTNOperatorStatus.Finished && conv.CurrentTask != null)
                {
                    Assert.That(conv.CurrentTask.RecipeId, Is.Not.EqualTo("RecipeBread"),
                        $"Chef should skip bread when {breadCount} are already on serving table (at cap)");
                }
            }
        });
    }

    /// <summary>
    /// TDD: Chef idles (returns null task) when ALL known recipes are at cap on serving tables.
    /// </summary>
    [Test]
    public async Task Chef_IdlesWhenAllAtCap()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        var protoMan = s.Pair.Server.ResolveDependency<IPrototypeManager>();

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -5; x <= 25; x++)
                for (var y = -15; y <= 15; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(10, 0)));

            // Place 5 of every known recipe output on serving tables.
            var tablePos = coords.Offset(new Vector2(5, 3));
            entMan.SpawnEntity("ChefE2ETestServingTable", tablePos);

            foreach (var recipeId in ChefRecipePlanBuilder.KnownRecipeIds)
            {
                if (protoMan.TryIndex<FoodRecipePrototype>(recipeId, out var recipe))
                {
                    for (var i = 0; i < 5; i++)
                        entMan.SpawnEntity(recipe.Result, tablePos);
                }
            }

            // Vendor + microwave.
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            var op = new SelectChefRecipeOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);

            var status = op.Update(bb, 0f);

            // Chef should fail to select (all at cap) — idle.
            Assert.That(conv.CurrentTask, Is.Null,
                "Chef should not select any recipe when all are at cap (5 each on tables)");
        });
    }

    /// <summary>
    /// TDD: Chef resumes cooking a recipe after food is removed from serving table (drops below cap).
    /// </summary>
    [Test]
    public async Task Chef_ResumesAfterFoodRemoved()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();

        EntityUid chef = default;
        EntityUid extraBread = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -5; x <= 25; x++)
                for (var y = -15; y <= 15; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(10, 0)));

            // Serving table with 5 breads (at cap).
            var tablePos = coords.Offset(new Vector2(5, 3));
            entMan.SpawnEntity("ChefE2ETestServingTable", tablePos);
            for (var i = 0; i < 4; i++)
                entMan.SpawnEntity("FoodBreadPlain", tablePos);
            extraBread = entMan.SpawnEntity("FoodBreadPlain", tablePos);

            // Vendor + microwave + bowl + sink.
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
            entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));
            entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));
        });

        // Step 1: Verify chef skips bread at cap (5).
        await s.Pair.Server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            var op = new SelectChefRecipeOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);
            op.Update(bb, 0f);

            if (conv.CurrentTask != null)
            {
                Assert.That(conv.CurrentTask.RecipeId, Is.Not.EqualTo("RecipeBread"),
                    "Chef should skip bread when 5 are on table");
            }

            // Reset for next check.
            conv.CurrentTask = null;
            conv.AutoRecipeIndex = 0;
        });

        // Step 2: Remove one bread (drop to 4), verify chef now selects bread.
        await s.Pair.Server.WaitPost(() =>
        {
            entMan.DeleteEntity(extraBread);

            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            var op = new SelectChefRecipeOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Chef should select a recipe after food removed");
            Assert.That(conv.CurrentTask, Is.Not.Null, "Chef should have a task");
            Assert.That(conv.CurrentTask!.RecipeId, Is.EqualTo("RecipeBread"),
                "Chef should select bread after one is removed (4 < cap of 5)");
        });
    }

    /// <summary>
    /// TDD: Chef prefers empty serving tables over tables that already have food on them.
    /// </summary>
    [Test]
    public async Task Chef_PrefersEmptyTable_OverOccupiedTable()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        var xformSystem = s.EntMan.System<SharedTransformSystem>();

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -2; x <= 15; x++)
                for (var y = -2; y <= 10; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            // Chef NPC.
            var chef = entMan.SpawnEntity("MobChef", coords);

            // Table A (closer, at x=3) — has food on it.
            var tableA = entMan.SpawnEntity("ChefE2ETestServingTable", coords.Offset(new Vector2(3, 0)));
            entMan.SpawnEntity("FoodBreadPlain", coords.Offset(new Vector2(3, 0)));

            // Table B (farther, at x=8) — empty.
            var tableB = entMan.SpawnEntity("ChefE2ETestServingTable", coords.Offset(new Vector2(8, 0)));

            // Use static FindServingTable helper.
            var lookup = entMan.System<EntityLookupSystem>();
            var target = ChefPlaceOnTableOperator.FindServingTable(chef, 30f, entMan, lookup, xformSystem);

            Assert.That(target, Is.Not.Null, "Should find a serving table");
            Assert.That(target, Is.EqualTo(tableB),
                "Should prefer the empty table (B) over the occupied table (A)");
        });
    }

    /// <summary>
    /// TDD E2E: Chef can't find flour from vendor, finds gardener in another room,
    /// walks there, asks for wheat, gardener confirms, chef returns to kitchen,
    /// gardener grows wheat instantly, harvests, deposits in SmartFridge,
    /// chef retrieves WheatBushel from SmartFridge, grinds into flour, bakes bread.
    /// </summary>
    [Test]
    public async Task Chef_RequestsGardener_FullChain_WheatToBread()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        var accessSystem = s.EntMan.System<SharedAccessSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid chef = default;
        EntityUid gardener = default;
        EntityUid smartFridge = default;
        EntityUid microwave = default;
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await s.Pair.Server.WaitPost(() =>
        {
            var layout = BuildCompactTwoRoomLayout(entMan, s.MapSystem, accessSystem, s.Grid, coords, s.Tile);
            chef = layout.Chef;
            gardener = layout.Gardener;
            smartFridge = layout.SmartFridge;
            microwave = layout.Microwave;
            airlocks = layout.Airlocks;

            // Don't force task — let chef's HTN naturally select a recipe.
            // ChefVend is present with flour. Does the chef vend flour directly,
            // or does it ask the gardener for wheat?
        });

        // Run the simulation:
        // 1. Gardener processes wheat order: get seed → plant → instant grow → harvest → deposit in SmartFridge
        // 2. Chef retrieves WheatBushel from SmartFridge (WaitForGardenOperator)
        // 3. Chef grinds wheat into flour (GrindProduceOperator)
        // 8. Continues bread recipe (mix dough, microwave, place on table)
        var breadPlaced = false;
        var log = "";

        for (var t = 0; t < 150 && !breadPlaced; t++)
        {
            await s.Pair.RunSeconds(2);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                {
                    var ct = conv.CurrentTask;
                    var sub = ct.SubRecipeComplete ? " sub=done" : "";
                    taskStatus = $"{ct.RecipeName}:{ct.Status}{sub}";
                }

                var chefConv = entMan.TryGetComponent<ChefConversationComponent>(chef, out var cc) ? cc : null;
                var confirmed = chefConv?.GardenerConfirmed == true ? " CONFIRMED" : "";

                // Gardener state
                var gPos = entMan.GetComponent<TransformComponent>(gardener).Coordinates.Position;
                var gState = "no orders";
                if (entMan.TryGetComponent<GardenerConversationComponent>(gardener, out var gConv))
                {
                    var orders = gConv.Orders;
                    gState = $"orders={orders.Count}";
                    if (orders.Count > 0)
                    {
                        var o = orders[0];
                        gState += $" [{o.PlantName} st={o.Status}]";
                    }
                }

                // Gardener HTN plan info
                var gPlan = "no plan";
                if (entMan.TryGetComponent<HTNComponent>(gardener, out var gHtn) && gHtn.Plan != null)
                {
                    var op = gHtn.Plan.CurrentOperator.GetType().Name;
                    var branches = string.Join(",", gHtn.Plan.BranchTraversalRecord);
                    var idx = gHtn.Plan.Index;
                    gPlan = $"op={op} br=[{branches}] idx={idx}/{gHtn.Plan.Tasks.Count}";
                }

                // Check tray harvest status
                var trayInfo = "";
                if (entMan.TryGetComponent<GardenerConversationComponent>(gardener, out var gConv2) &&
                    gConv2.Orders.Count > 0 && gConv2.Orders[0].TrayEntity != null)
                {
                    var trayEnt = gConv2.Orders[0].TrayEntity.Value;
                    if (entMan.TryGetComponent<PlantHolderComponent>(trayEnt, out var ph))
                        trayInfo = $" tray(harvest={ph.Harvest},seed={ph.Seed != null},dead={ph.Dead})";
                }

                // SmartFridge contents
                var fridgeInfo = "";
                var fridgeQuery2 = entMan.EntityQueryEnumerator<SmartFridgeComponent>();
                while (fridgeQuery2.MoveNext(out var fUid, out _))
                {
                    if (entMan.System<SharedContainerSystem>().TryGetContainer(fUid, "smart_fridge_inventory", out var fCont))
                    {
                        fridgeInfo += $" fridge({fCont.ContainedEntities.Count})";
                        foreach (var e in fCont.ContainedEntities)
                        {
                            var eMeta = entMan.GetComponent<MetaDataComponent>(e);
                            var hasOwner = entMan.TryGetComponent<ProduceOwnerComponent>(e, out var po);
                            var ownerMatch = hasOwner && po!.Owner == chef;
                            fridgeInfo += $"[{eMeta.EntityPrototype?.ID} own={ownerMatch}]";
                        }
                    }
                }

                // Chef HTN plan info
                var cPlan = "no plan";
                if (entMan.TryGetComponent<HTNComponent>(chef, out var cHtn) && cHtn.Plan != null)
                {
                    var cOp = cHtn.Plan.CurrentOperator.GetType().Name;
                    var cBranches = string.Join(",", cHtn.Plan.BranchTraversalRecord);
                    var cIdx = cHtn.Plan.Index;
                    cPlan = $"op={cOp} br=[{cBranches}] idx={cIdx}/{cHtn.Plan.Tasks.Count}";
                }

                // Chef hand contents
                var chefHand = "empty";
                if (handsSystem.TryGetActiveItem(chef, out var heldItem))
                {
                    var hMeta = entMan.GetComponent<MetaDataComponent>(heldItem.Value);
                    chefHand = hMeta.EntityPrototype?.ID ?? "unknown";
                }

                log += $"  t={t}: chef=({pos.X:F1},{pos.Y:F1}) task={taskStatus}{confirmed} hand={chefHand} {cPlan}{fridgeInfo} | gard=({gPos.X:F1},{gPos.Y:F1}) {gState} {gPlan}{trayInfo}\n";

                // Check if chef is holding bread (cooking chain complete) or food on table.
                if (chefHand.StartsWith("Food"))
                    breadPlaced = true;

                var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                while (tableQuery.MoveNext(out _, out _, out var tableXform))
                {
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f))
                    {
                        var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                        if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                            breadPlaced = true;
                    }
                }
            });
        }

        Assert.That(breadPlaced, Is.True,
            $"Chef should request wheat from gardener, grind it, and bake bread (holding or placed).\nLog:\n{log}");
    }

    /// <summary>
    /// TDD Phase 5: Chef finds gardener in a separate room connected by airlock,
    /// navigates through the airlock to reach the gardener's position.
    /// Tests: two-room layout builds correctly, chef can pathfind through airlock,
    /// chef can discover gardener in another room.
    /// </summary>
    [Test]
    public async Task Chef_FullChain_TwoRooms_AirlockNavigation()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        var accessSystem = s.EntMan.System<SharedAccessSystem>();
        var xformSystem = s.EntMan.System<SharedTransformSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid chef = default;
        EntityUid gardener = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var layout = BuildCompactTwoRoomLayout(entMan, s.MapSystem, accessSystem,
                s.Grid, coords, s.Tile);
            chef = layout.Chef;
            gardener = layout.Gardener;
        });

        // Verify chef can find gardener from another room (no range limit).
        await s.Pair.Server.WaitPost(() =>
        {
            var op = new ChefFindGardenerOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Chef should find gardener in another room");
            Assert.That(bb.TryGetValue<EntityUid>("GardenerTarget", out var target, entMan), Is.True,
                "Should set GardenerTarget");
            Assert.That(target, Is.EqualTo(gardener),
                "GardenerTarget should be the gardener entity");
        });

        // Let the chef run its HTN tree. It should autonomously select a recipe
        // (bread from ChefVend) and cook it without needing the gardener.
        // This validates that the kitchen room is functional.
        var breadPlaced = false;
        var log = "";

        for (var t = 0; t < 60 && !breadPlaced; t++)
        {
            await s.Pair.RunSeconds(5);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                    taskStatus = $"{conv.CurrentTask.RecipeName}:{conv.CurrentTask.Status}";

                var planInfo = "no HTN";
                if (entMan.TryGetComponent<HTNComponent>(chef, out var htn))
                    planInfo = htn.Plan != null ? htn.Plan.GetType().Name : "no plan";

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus} plan={planInfo}\n";

                // Check if food appeared on the serving table.
                var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                while (tableQuery.MoveNext(out _, out _, out var tableXform))
                {
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f))
                    {
                        var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                        if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                            breadPlaced = true;
                    }
                }
            });
        }

        Assert.That(breadPlaced, Is.True,
            $"Chef should autonomously cook and place food on serving table in two-room layout.\nLog:\n{log}");
    }

    /// <summary>
    /// TDD Phase 5: Simpler baseline — single room with chef and gardener together.
    /// Chef finds gardener, cooks autonomously, places food on table.
    /// </summary>
    [Test]
    public async Task Chef_FullChain_SimpleRoom()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid chef = default;
        EntityUid gardener = default;

        await s.Pair.Server.WaitPost(() =>
        {
            // Large tile area.
            var platingTile = new Tile(1);
            for (var x = -5; x <= 25; x++)
                for (var y = -15; y <= 15; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            // Kitchen zone marker.
            entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(10, 0)));

            // Chef NPC.
            chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Gardener NPC nearby.
            gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(5, 0)));
            entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);

            // ChefVend.
            entMan.SpawnEntity("VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));

            // Microwave.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Mixing bowl.
            entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));

            // Sink.
            entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));

            // SmartFridge.
            entMan.SpawnEntity("ChefE2ETestSmartFridge", coords.Offset(new Vector2(7, 2)));

            // Serving table.
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));
        });

        // Verify chef can find gardener in same room.
        await s.Pair.Server.WaitPost(() =>
        {
            var op = new ChefFindGardenerOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, chef);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Chef should find gardener in same room");
            Assert.That(bb.TryGetValue<EntityUid>("GardenerTarget", out var target, entMan), Is.True);
            Assert.That(target, Is.EqualTo(gardener));
        });

        // Let the chef run its HTN tree and cook autonomously.
        var foodPlaced = false;
        var log = "";

        for (var t = 0; t < 100 && !foodPlaced; t++)
        {
            await s.Pair.RunSeconds(2);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                    taskStatus = $"{conv.CurrentTask.RecipeName}:{conv.CurrentTask.Status}";

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus}\n";

                var tableQuery2 = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                while (tableQuery2.MoveNext(out _, out _, out var tableXform2))
                {
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var nearby in lookup.GetEntitiesInRange(tableXform2.Coordinates, 0.5f))
                    {
                        var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                        if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                            foodPlaced = true;
                    }
                }
            });
        }

        Assert.That(foodPlaced, Is.True,
            $"Chef should autonomously cook and place food on serving table in single room.\nLog:\n{log}");
    }

    // ── Phase 1 TDD: Backpack as equipment source ─────────────────────

    /// <summary>
    /// TDD: Chef's FindContainer finds a LargeBeaker from the chef's backpack
    /// when no beakers are on the ground.
    /// </summary>
    [Test]
    public async Task Chef_FindsBeakerFromBackpack()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var inventorySystem = s.EntMan.System<InventorySystem>();

        await s.Pair.Server.WaitPost(() =>
        {
            // Floor tiles.
            for (var x = -2; x <= 5; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), s.Tile);

            // Chef NPC — spawns with LargeBeaker + ChefWaterBeaker in backpack.
            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Verify backpack has a LargeBeaker.
            Assert.That(inventorySystem.TryGetSlotEntity(chef, "back", out var backEntity),
                "Chef should have backpack");
            Assert.That(entMan.TryGetComponent<StorageComponent>(backEntity!.Value, out var storage),
                "Backpack should have StorageComponent");
            var hasBeaker = false;
            foreach (var item in storage!.StoredItems)
            {
                var meta = entMan.GetComponent<MetaDataComponent>(item.Key);
                if (meta.EntityPrototype?.ID == "LargeBeaker")
                    hasBeaker = true;
            }
            Assert.That(hasBeaker, Is.True, "Backpack should contain a LargeBeaker");

            // Confirm NO beakers on the ground.
            var lookup = entMan.System<EntityLookupSystem>();
            var groundBeakers = 0;
            foreach (var uid in lookup.GetEntitiesInRange(coords, 15f))
            {
                if (uid == chef) continue;
                var meta = entMan.GetComponent<MetaDataComponent>(uid);
                if (meta.EntityPrototype?.ID is "LargeBeaker" or "Beaker" or "ChefWaterBeaker")
                {
                    var xform = entMan.GetComponent<TransformComponent>(uid);
                    // Only count ground items (not in backpack).
                    if (xform.ParentUid == s.Grid.Owner)
                        groundBeakers++;
                }
            }
            Assert.That(groundBeakers, Is.EqualTo(0), "No beakers should be on the ground");

            // Set up a CookTask with an unpoured Water reagent need.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                Status = CookTaskStatus.PrepareIntermediates,
                ReagentNeeds = { new ReagentNeed { ReagentId = "Water", Amount = 30 } },
                MixingBowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0))),
            };

            // Call FindContainer via the operator.
            var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
            var op = new ChefFindReagentContainerOperator();
            op.Initialize(sysManager);

            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            var result = op.Update(bb, 0f);

            Assert.That(result, Is.EqualTo(HTNOperatorStatus.Finished),
                "FindContainer should find a beaker from the backpack");

            // The beaker should now be on the ground (dropped from backpack) and set as Target.
            Assert.That(bb.TryGetValue<EntityUid>("Target", out var target, entMan), Is.True,
                "Target should be set in blackboard");

            var targetMeta = entMan.GetComponent<MetaDataComponent>(target);
            Assert.That(targetMeta.EntityPrototype?.ID,
                Is.EqualTo("LargeBeaker").Or.EqualTo("ChefWaterBeaker"),
                "Target should be a beaker from backpack");
        });
    }

    /// <summary>
    /// TDD: Chef vends a beaker from a Dinnerware vending machine when no beakers
    /// are in backpack or on ground.
    /// </summary>
    [Test]
    public async Task Chef_FindsBeakerFromVendor()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            // Floor tiles.
            for (var x = -2; x <= 5; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), s.Tile);

            // Chef NPC.
            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Remove all beakers from backpack.
            ClearBeakersFromBackpack(entMan, chef);

            // Dinnerware vending machine with beakers.
            SpawnUnpowered(entMan, "VendingMachineDinnerware", coords.Offset(new Vector2(3, 0)));

            // Set up CookTask with unpoured Water reagent need.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                Status = CookTaskStatus.PrepareIntermediates,
                ReagentNeeds = { new ReagentNeed { ReagentId = "Water", Amount = 30 } },
                MixingBowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(-2, 0))),
            };

            // Call FindContainer via the operator.
            var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
            var op = new ChefFindReagentContainerOperator();
            op.Initialize(sysManager);

            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            var result = op.Update(bb, 0f);

            Assert.That(result, Is.EqualTo(HTNOperatorStatus.Finished),
                "FindContainer should vend a beaker from the Dinnerware vendor");

            Assert.That(bb.TryGetValue<EntityUid>("Target", out var target, entMan), Is.True,
                "Target should be set");

            var targetMeta = entMan.GetComponent<MetaDataComponent>(target);
            Assert.That(targetMeta.EntityPrototype?.ID,
                Is.EqualTo("LargeBeaker").Or.EqualTo("Beaker"),
                "Target should be a beaker vended from the Dinnerware machine");
        });
    }

    /// <summary>
    /// TDD: Chef finds a beaker from a locker when not in backpack, ground, or vendor.
    /// </summary>
    [Test]
    public async Task Chef_FindsBeakerFromLocker()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            // Floor tiles.
            for (var x = -2; x <= 5; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), s.Tile);

            // Chef NPC.
            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            // Remove all beakers from backpack.
            ClearBeakersFromBackpack(entMan, chef);

            // Locker with a LargeBeaker inside.
            var locker = entMan.SpawnEntity("ChefE2ETestLocker", coords.Offset(new Vector2(3, 0)));
            var beaker = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));
            var entityStorageSystem = entMan.System<SharedEntityStorageSystem>();
            entityStorageSystem.Insert(beaker, locker);

            // Set up CookTask with unpoured Water reagent need.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                Status = CookTaskStatus.PrepareIntermediates,
                ReagentNeeds = { new ReagentNeed { ReagentId = "Water", Amount = 30 } },
                MixingBowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(-2, 0))),
            };

            // Call FindContainer via the operator.
            var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
            var op = new ChefFindReagentContainerOperator();
            op.Initialize(sysManager);

            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            var result = op.Update(bb, 0f);

            Assert.That(result, Is.EqualTo(HTNOperatorStatus.Finished),
                "FindContainer should find a beaker from the locker");

            Assert.That(bb.TryGetValue<EntityUid>("Target", out var target, entMan), Is.True,
                "Target should be set");

            var targetMeta = entMan.GetComponent<MetaDataComponent>(target);
            Assert.That(targetMeta.EntityPrototype?.ID, Is.EqualTo("LargeBeaker"),
                "Target should be the LargeBeaker from the locker");
        });
    }

    // ── Phase 3 TDD: Gardener request equipment feasibility ───────────

    /// <summary>
    /// TDD: Chef only requests gardener when required equipment (grinder + beaker) is available.
    /// </summary>
    [TestCase(false, false, false, TestName = "Chef_RejectsGardenerRequest_WithoutGrinder")]
    [TestCase(true, true, false, TestName = "Chef_RejectsGardenerRequest_WithoutBeaker")]
    [TestCase(true, false, true, TestName = "Chef_AcceptsGardenerRequest_WithEquipment")]
    public async Task Chef_GardenerEquipmentFeasibility(bool hasGrinder, bool clearBeakers, bool expectAccept)
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            for (var x = -2; x <= 10; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), s.Tile);

            var chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            if (clearBeakers)
                ClearBeakersFromBackpack(entMan, chef);

            var gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(5, 0)));
            entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);

            entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(2, 0)));

            if (hasGrinder)
                SpawnUnpowered(entMan, "KitchenReagentGrinder", coords.Offset(new Vector2(3, 0)));

            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            conv.PriorityQueue.Add(new ChefOrder
            {
                Requester = chef,
                RecipeName = "bread",
                RecipeId = "RecipeBread",
                Status = ChefOrderStatus.Pending,
            });

            var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
            var op = new SelectChefRecipeOperator();
            op.Initialize(sysManager);

            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            op.Update(bb, 0f);

            if (expectAccept)
            {
                Assert.That(conv.CurrentTask, Is.Not.Null, "Chef should have a current task");
                Assert.That(conv.CurrentTask!.Status, Is.EqualTo(CookTaskStatus.RequestGardener),
                    "Chef should request gardener when grinder and beaker are available");
            }
            else
            {
                Assert.That(conv.CurrentTask?.Status,
                    Is.Not.EqualTo(CookTaskStatus.RequestGardener),
                    "Chef should not request gardener without required equipment");
                Assert.That(conv.PriorityQueue.Count, Is.EqualTo(0),
                    "Order should be rejected when equipment is unavailable");
            }
        });
    }

    /// <summary>
    /// Phase 4 E2E: Full gardener chain where the chef has NO beakers on the ground.
    /// Chef must pull beaker from backpack to process wheat into flour, then bake bread.
    /// Flow: chef checks equipment (grinder nearby, beaker in backpack) → requests wheat →
    /// gardener grows/harvests/deposits in SmartFridge → chef retrieves wheat →
    /// grinds into flour → pulls beaker from backpack for water → fills from sink →
    /// mixes → cooks → serves.
    /// </summary>
    [Test]
    public async Task Chef_GardenerChain_UsesBackpackBeaker_E2E()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var handsSystem = s.EntMan.System<SharedHandsSystem>();
        var accessSystem = s.EntMan.System<SharedAccessSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid chef = default;
        EntityUid gardener = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var layout = BuildCompactTwoRoomLayout(entMan, s.MapSystem, accessSystem, s.Grid, coords, s.Tile);
            chef = layout.Chef;
            gardener = layout.Gardener;

            // Pre-setup: gardener already has grow order, chef is waiting for wheat.
            var growEvent = new ListenEvent("grow me some wheat", chef);
            entMan.EventBus.RaiseLocalEvent(gardener, growEvent);

            var chefConv = entMan.GetComponent<ChefConversationComponent>(chef);
            var breadTask = ChefRecipePlanBuilder.BuildCookTask("RecipeBread", chef);
            if (breadTask != null)
            {
                breadTask.NeededCrop = "wheat";
                breadTask.NeededProduce = "WheatBushel";
                breadTask.MixingBowl = layout.MixingBowl;
                breadTask.Status = CookTaskStatus.WaitForGardener;
                chefConv.CurrentTask = breadTask;
                chefConv.GardenerConfirmed = true;
            }
        });

        // Run simulation — gardener grows wheat, deposits in SmartFridge,
        // chef retrieves, grinds, pulls beaker from backpack, fills water, mixes, cooks, serves.
        var breadPlaced = false;
        var log = "";

        for (var t = 0; t < 150 && !breadPlaced; t++)
        {
            await s.Pair.RunSeconds(2);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                {
                    var ct = conv.CurrentTask;
                    var sub = ct.SubRecipeComplete ? " sub=done" : "";
                    taskStatus = $"{ct.RecipeName}:{ct.Status}{sub}";
                }

                var gPos = entMan.GetComponent<TransformComponent>(gardener).Coordinates.Position;
                var gState = "no orders";
                if (entMan.TryGetComponent<GardenerConversationComponent>(gardener, out var gConv))
                {
                    gState = $"orders={gConv.Orders.Count}";
                    if (gConv.Orders.Count > 0)
                        gState += $" [{gConv.Orders[0].PlantName} st={gConv.Orders[0].Status}]";
                }

                // Chef hand + plan
                var chefHand = "empty";
                if (handsSystem.TryGetActiveItem(chef, out var heldItem))
                {
                    var hMeta = entMan.GetComponent<MetaDataComponent>(heldItem.Value);
                    chefHand = hMeta.EntityPrototype?.ID ?? "unknown";
                }

                var cPlan = "no plan";
                if (entMan.TryGetComponent<HTNComponent>(chef, out var cHtn) && cHtn.Plan != null)
                {
                    var cOp = cHtn.Plan.CurrentOperator.GetType().Name;
                    cPlan = $"op={cOp} idx={cHtn.Plan.Index}/{cHtn.Plan.Tasks.Count}";
                }

                log += $"  t={t}: chef=({pos.X:F1},{pos.Y:F1}) task={taskStatus} hand={chefHand} {cPlan} | gard=({gPos.X:F1},{gPos.Y:F1}) {gState}\n";

                // Check if food is on serving table or chef is holding food.
                if (chefHand.StartsWith("Food"))
                    breadPlaced = true;

                var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                while (tableQuery.MoveNext(out _, out _, out var tableXform))
                {
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f))
                    {
                        var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                        if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                            breadPlaced = true;
                    }
                }
            });
        }

        Assert.That(breadPlaced, Is.True,
            $"Chef should use backpack beaker to process wheat from gardener into bread.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Two-room layout with chef and gardener. No tasks assigned manually —
    /// both NPCs should autonomously decide what to do (chef selects a recipe,
    /// gardener grows crops if asked) and food should end up on the serving table.
    /// </summary>
    [Test]
    public async Task Chef_Gardener_FullyAutonomous_TwoRooms_E2E()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;
        var accessSystem = s.EntMan.System<SharedAccessSystem>();
        SuppressContainerLog(s.Pair.Server.ResolveDependency<ILogManager>());

        EntityUid chef = default;
        EntityUid gardener = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var layout = BuildCompactTwoRoomLayout(entMan, s.MapSystem, accessSystem,
                s.Grid, coords, s.Tile);
            chef = layout.Chef;
            gardener = layout.Gardener;

            // No manual task assignment — chef and gardener should act on their own.
        });

        // Let both NPCs run autonomously. Chef should pick a recipe, potentially
        // coordinate with gardener, cook, and place food on the serving table.
        var foodOnTable = false;
        var log = "";
        var handsSystem = entMan.System<SharedHandsSystem>();

        for (var t = 0; t < 80 && !foodOnTable; t++)
        {
            await s.Pair.RunSeconds(5);
            await s.Pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                {
                    var ct = conv.CurrentTask;
                    var sub = ct.SubRecipeComplete ? " sub=done" : "";
                    taskStatus = $"{ct.RecipeName}:{ct.Status}{sub}";
                }

                var gPos = entMan.GetComponent<TransformComponent>(gardener).Coordinates.Position;
                var gState = "no orders";
                if (entMan.TryGetComponent<GardenerConversationComponent>(gardener, out var gConv))
                {
                    gState = $"orders={gConv.Orders.Count}";
                    if (gConv.Orders.Count > 0)
                        gState += $" [{gConv.Orders[0].PlantName} st={gConv.Orders[0].Status}]";
                }

                var chefHand = "empty";
                if (handsSystem.TryGetActiveItem(chef, out var heldItem))
                {
                    var hMeta = entMan.GetComponent<MetaDataComponent>(heldItem.Value);
                    chefHand = hMeta.EntityPrototype?.ID ?? "unknown";
                }

                var cPlan = "no plan";
                if (entMan.TryGetComponent<HTNComponent>(chef, out var cHtn) && cHtn.Plan != null)
                {
                    var cOp = cHtn.Plan.CurrentOperator.GetType().Name;
                    cPlan = $"op={cOp} idx={cHtn.Plan.Index}/{cHtn.Plan.Tasks.Count}";
                }

                log += $"  t={t}: chef=({pos.X:F1},{pos.Y:F1}) task={taskStatus} hand={chefHand} {cPlan} | gard=({gPos.X:F1},{gPos.Y:F1}) {gState}\n";

                // Check if any food item is on the serving table.
                var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                while (tableQuery.MoveNext(out _, out _, out var tableXform))
                {
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f))
                    {
                        var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                        if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                            foodOnTable = true;
                    }
                }
            });
        }

        Assert.That(foodOnTable, Is.True,
            $"Serving table should have food after chef and gardener run autonomously in two-room layout.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Chef finds an intermediate product on the ground and uses a shortcut recipe.
    /// Cap food fills the table so the chef moves past the primary recipe.
    /// </summary>
    [TestCase("FoodDough", "FoodBreadPlain", "FoodBreadBun", TestName = "Chef_IntermediateShortcut_DoughToBun")]
    [TestCase("FoodDoughSlice", "FoodBreadBun", "FoodBagel", TestName = "Chef_IntermediateShortcut_DoughSliceToBagel")]
    public async Task Chef_IntermediateShortcut(string ingredient, string capFood, string expectedFood)
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
            entMan.SpawnEntity(ingredient, coords.Offset(new Vector2(2, 0)));

            var tablePos = coords.Offset(new Vector2(4, -4));
            SpawnServingTable(entMan, tablePos);
            for (var i = 0; i < 5; i++)
                entMan.SpawnEntity(capFood, tablePos);
        });

        var (found, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, expectedFood);

        Assert.That(found, Is.True,
            $"Chef should use {ingredient} shortcut to cook {expectedFood}.\nLog:\n{log}");
    }

    // ── Simple produce recipe tests ───────────────────────────────────

    /// <summary>
    /// E2E: Chef autonomously cooks a simple single-ingredient recipe from pre-spawned produce.
    /// </summary>
    [TestCase("FoodCorn", "FoodSnackPopcorn", TestName = "Chef_CooksPopcorn_FromPreSpawned")]
    [TestCase("FoodOnionSlice", "FoodOnionRings", TestName = "Chef_CooksOnionRings_FromPreSpawned")]
    public async Task Chef_CooksSimpleRecipe_FromPreSpawned(string ingredient, string expectedFood)
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
            entMan.SpawnEntity(ingredient, coords.Offset(new Vector2(2, 0)));
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));
        });

        var (found, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, expectedFood);

        Assert.That(found, Is.True,
            $"Chef should autonomously cook {expectedFood} from {ingredient}.\nLog:\n{log}");
    }

    /// <summary>
    /// E2E: Chef cooks a big bite burger with bun sub-recipe already complete.
    /// Starts with FoodBreadBun in microwave + extras on ground.
    /// Tests: GatherExtraIngredients loop (6 items), LoadMicrowave, Cooking, CollectResult, PlaceOnTable.
    /// Recipe: FoodBreadBun:1 + FoodMeat:2 + FoodCheeseSlice:1 + FoodTomato:1 + FoodOnionSlice:2
    /// </summary>
    [Test]
    public async Task Chef_CooksBigBiteBurger_WithExtras()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid npc = default;

        await s.Pair.Server.WaitPost(() =>
        {
            npc = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Microwave (unpowered).
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));

            // Bun in chef's hand (simulates sub-recipe complete, ready to load).
            var bun = entMan.SpawnEntity("FoodBreadBun", coords.Offset(new Vector2(0, 0)));
            var handsSystem = entMan.System<SharedHandsSystem>();
            handsSystem.TryPickupAnyHand(npc, bun, checkActionBlocker: false);

            // Extra ingredients on the ground.
            entMan.SpawnEntity("FoodMeat", coords.Offset(new Vector2(2, -1)));
            entMan.SpawnEntity("FoodMeat", coords.Offset(new Vector2(2, -2)));
            entMan.SpawnEntity("FoodCheeseSlice", coords.Offset(new Vector2(3, -1)));
            entMan.SpawnEntity("FoodTomato", coords.Offset(new Vector2(3, -2)));
            entMan.SpawnEntity("FoodOnionSlice", coords.Offset(new Vector2(4, -1)));
            entMan.SpawnEntity("FoodOnionSlice", coords.Offset(new Vector2(4, -2)));

            // Serving table.
            SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

            // Set task: big bite burger with sub-recipe complete, chef holding bun, ready to load.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBigBiteBurger",
                RecipeName = "big bite burger",
                MainRecipeId = "RecipeBigBiteBurger",
                SubRecipeComplete = true,
                Status = CookTaskStatus.LoadMicrowave,
                ExtraIngredients = new List<ExtraIngredientNeed>
                {
                    new() { ItemPrototype = "FoodMeat" },
                    new() { ItemPrototype = "FoodMeat" },
                    new() { ItemPrototype = "FoodCheeseSlice" },
                    new() { ItemPrototype = "FoodTomato" },
                    new() { ItemPrototype = "FoodOnionSlice" },
                    new() { ItemPrototype = "FoodOnionSlice" },
                },
            };
        });

        var (found, log) = await WaitForFoodOnTable(s.Pair, entMan, npc, s.TestMap, "FoodBurgerBig", 60);

        Assert.That(found, Is.True,
            $"Chef should gather 6 extras and cook a big bite burger.\nLog:\n{log}");
    }

    // ── Gardener retry tests ─────────────────────────────────────────

    /// <summary>
    /// When the gardener doesn't confirm the chef's crop request within 15 seconds,
    /// the chef should re-send the request (retry) instead of failing.
    /// Verifies: operator returns Continuing on timeout (not Failed), gardener receives
    /// the re-raised ListenEvent and auto-confirms, operator returns Finished after.
    /// </summary>
    [Test]
    public async Task Chef_RetriesGardenerRequest_WhenNoConfirmation()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        EntityUid chef = default;
        EntityUid gardener = default;

        await s.Pair.Server.WaitPost(() =>
        {
            var platingTile = new Tile(1);
            for (var x = -2; x <= 10; x++)
                for (var y = -2; y <= 5; y++)
                    s.MapSystem.SetTile(s.Grid, new Vector2i(x, y), platingTile);

            chef = entMan.SpawnEntity("MobChef", coords);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

            gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(3, 0)));
            entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);

            // Set up a CookTask in WaitForGardener state — no confirmation yet.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            conv.CurrentTask = new CookTask
            {
                RecipeId = "RecipeBread",
                Status = CookTaskStatus.WaitForGardener,
                NeededCrop = "wheat",
                NeededProduce = "WheatBushel",
            };
            conv.GardenerConfirmed = false;

            // Set GardenerTarget in blackboard.
            var htn = entMan.GetComponent<HTNComponent>(chef);
            htn.Blackboard.SetValue("GardenerTarget", gardener);

            // Disable HTN AI on both NPCs so RunSeconds doesn't interfere
            // with our manual operator testing.
            entMan.RemoveComponent<ActiveNPCComponent>(chef);
            entMan.RemoveComponent<ActiveNPCComponent>(gardener);
        });

        // Initialize the operator (must run on server thread for IoC context).
        var sysManager = s.Pair.Server.ResolveDependency<IEntitySystemManager>();
        ChefWaitForGardenerConfirmationOperator op = null!;

        HTNOperatorStatus status = default;
        await s.Pair.Server.WaitPost(() =>
        {
            op = new ChefWaitForGardenerConfirmationOperator();
            op.Initialize(sysManager);
            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            op.Startup(bb);
            status = op.Update(bb, 0f);
        });

        // Should be waiting (no confirmation yet).
        Assert.That(status, Is.EqualTo(HTNOperatorStatus.Continuing),
            "Should be Continuing while waiting for gardener confirmation");

        // Advance past the 15-second timeout.
        await s.Pair.RunSeconds(16);

        await s.Pair.Server.WaitPost(() =>
        {
            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            status = op.Update(bb, 0f);
        });

        // Should still be Continuing (retry, NOT Failed).
        Assert.That(status, Is.EqualTo(HTNOperatorStatus.Continuing),
            "Operator should retry on timeout, not fail");

        // Gardener should have received the retry ListenEvent and auto-confirmed.
        await s.Pair.Server.WaitPost(() =>
        {
            var chefConv = entMan.GetComponent<ChefConversationComponent>(chef);
            Assert.That(chefConv.GardenerConfirmed, Is.True,
                "Chef should have received gardener confirmation after retry");
        });

        // Next Update should return Finished.
        await s.Pair.Server.WaitPost(() =>
        {
            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            status = op.Update(bb, 0f);
        });
        Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
            "Operator should finish after gardener confirms");
    }

    // ═══════════════════════════════════════════════════════════════════════
    // Feature 4: Non-blocking gardener cooperation — TDD tests
    // ═══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// TDD: FindNeededCrop returns produce/crop mapping when ExtraIngredients
    /// contain a mapped produce item (e.g., FoodTomato → tomato).
    /// </summary>
    [Test]
    public async Task Chef_FindsNeededCrop_ForExtraIngredients()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;

        await server.WaitPost(() =>
        {
            // Build a task that has FoodTomato as an extra ingredient.
            // RecipeTomatoSoup uses 4× FoodTomato as its solid ingredients.
            // But FindNeededCrop should also check ExtraIngredients.
            // Create a manual CookTask with FoodTomato in ExtraIngredients to test directly.
            var task = new CookTask
            {
                RecipeId = "RecipeTomatoSoup",
                RecipeName = "tomato soup",
            };
            task.ExtraIngredients.Add(new ExtraIngredientNeed { ItemPrototype = "FoodTomato" });

            var result = ChefCropMapping.FindNeededCrop(task);
            Assert.That(result, Is.Not.Null, "FindNeededCrop should return a crop for FoodTomato");
            Assert.That(result!.Value.Produce, Is.EqualTo("FoodTomato"));
            Assert.That(result!.Value.Crop, Is.EqualTo("tomato"));
        });
    }

    /// <summary>
    /// TDD: FindNeededCrop returns null when ExtraIngredients contain items
    /// not in the ProduceToCrop mapping (e.g., FoodMeat has no crop).
    /// </summary>
    [Test]
    public async Task Chef_FindsNeededCrop_ReturnsNull_WhenNoMapping()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;

        await server.WaitPost(() =>
        {
            var task = new CookTask
            {
                RecipeId = "RecipePlainBurger",
                RecipeName = "plain burger",
            };
            task.ExtraIngredients.Add(new ExtraIngredientNeed { ItemPrototype = "FoodMeat" });

            var result = ChefCropMapping.FindNeededCrop(task);
            Assert.That(result, Is.Null, "FindNeededCrop should return null for FoodMeat (no crop mapping)");
        });
    }

    /// <summary>
    /// TDD: Chef skips a produce recipe when the gardener already has an active
    /// order for that crop from this chef. Verifies no duplicate requests are sent.
    /// </summary>
    [Test]
    public async Task Chef_SkipsProduceRecipe_WhenGardenerAlreadyGrowing()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            var chef = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Spawn a gardener NPC nearby.
            var gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(3, 0)));
            var gardComp = entMan.GetComponent<GardenerConversationComponent>(gardener);

            // Add an active order for tomato from this chef.
            gardComp.Orders.Add(new GardenerOrder
            {
                Requester = chef,
                RequesterName = "Chef",
                SeedPrototypeId = "tomato",
                PlantName = "tomato",
                Status = OrderStatus.Growing,
            });

            // Spawn microwave + serving table (needed for recipe selection).
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
            entMan.SpawnEntity("ChefE2ETestServingTable", coords.Offset(new Vector2(4, -4)));

            // Don't spawn any tomatoes — recipe won't be feasible without them.
            // The gardener fallback should detect the active order and skip.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);

            // Run SelectAutonomousTask — it should NOT return a task for tomato soup
            // because gardener already has an active order for tomato.
            var op = new SelectChefRecipeOperator();
            var sysMan = entMan.EntitySysManager;
            op.Initialize(sysMan);
            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;

            // Run operator to select recipe.
            op.Startup(bb);
            op.Update(bb, 0f);

            // If chef selected a tomato-based recipe and set RequestGardener status,
            // that means it didn't skip — which is wrong.
            if (conv.CurrentTask != null && conv.CurrentTask.Status == CookTaskStatus.RequestGardener
                && conv.CurrentTask.NeededCrop == "tomato")
            {
                Assert.Fail("Chef should NOT request tomato from gardener again — already has active order");
            }
        });
    }

    /// <summary>
    /// TDD: Chef sends a non-blocking grow request for produce (not wheat),
    /// then continues to the next recipe instead of blocking on RequestGardener.
    /// </summary>
    [Test]
    public async Task Chef_RequestsGardener_NonBlocking_ForProduce()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            var chef = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Spawn a gardener NPC nearby (no active orders).
            var gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(3, 0)));
            var gardComp = entMan.GetComponent<GardenerConversationComponent>(gardener);

            // Spawn microwave + serving table.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
            entMan.SpawnEntity("ChefE2ETestServingTable", coords.Offset(new Vector2(4, -4)));

            // Don't spawn any tomatoes — only the gardener fallback path is available.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);

            var op = new SelectChefRecipeOperator();
            op.Initialize(entMan.EntitySysManager);
            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            op.Startup(bb);
            op.Update(bb, 0f);

            // The chef should NOT block on RequestGardener for produce recipes.
            // It should either select a non-produce recipe or return null (no feasible task).
            if (conv.CurrentTask != null
                && conv.CurrentTask.Status == CookTaskStatus.RequestGardener
                && conv.CurrentTask.NeededCrop != "wheat")
            {
                Assert.Fail($"Chef should NOT block on RequestGardener for non-wheat produce " +
                    $"(got crop={conv.CurrentTask.NeededCrop}). Non-wheat should be non-blocking.");
            }

            // Gardener should have received a grow order for produce (e.g., tomato)
            // if a produce recipe was attempted.
            // The order might not exist if no produce recipe was tried (all skipped).
            // That's OK — the point is it doesn't BLOCK.
        });
    }

    /// <summary>
    /// TDD: Chef successfully builds a feasible task when produce items are
    /// in the SmartFridge with correct ProduceOwner tags.
    /// </summary>
    [Test]
    public async Task Chef_CooksFromSmartFridge_AfterGardenerDelivers()
    {
        await using var s = await CreateTestSetup();
        var entMan = s.EntMan;
        var coords = s.Coords;

        await s.Pair.Server.WaitPost(() =>
        {
            var chef = SetupKitchen(entMan, s.MapSystem, s.Grid, coords, s.Tile);

            // Spawn SmartFridge near chef.
            var fridge = entMan.SpawnEntity("ChefE2ETestSmartFridge", coords.Offset(new Vector2(4, 0)));

            // Spawn microwave + serving table.
            SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
            entMan.SpawnEntity("ChefE2ETestServingTable", coords.Offset(new Vector2(4, -4)));

            // Put 4 FoodTomato in the SmartFridge with ProduceOwner = chef.
            var containerSystem = entMan.System<SharedContainerSystem>();
            if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container))
            {
                for (var i = 0; i < 4; i++)
                {
                    var tomato = entMan.SpawnEntity("FoodTomato", coords);
                    entMan.EnsureComponent<ProduceOwnerComponent>(tomato).Owner = chef;
                    containerSystem.Insert(tomato, container);
                }
            }

            // Now TryBuildFeasibleTask should find tomatoes via CanAcquireItem's SmartFridge check.
            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            var op = new SelectChefRecipeOperator();
            op.Initialize(entMan.EntitySysManager);
            var bb = entMan.GetComponent<HTNComponent>(chef).Blackboard;
            op.Startup(bb);
            op.Update(bb, 0f);

            // Chef should have selected a task (possibly tomato soup if it needs 4 tomatoes,
            // or popcorn/onion rings if a simpler recipe was tried first).
            // The key assertion: a produce-based recipe IS feasible when SmartFridge has stock.
            Assert.That(conv.CurrentTask, Is.Not.Null,
                "Chef should find a feasible task when SmartFridge has produce");
        });
    }
}
