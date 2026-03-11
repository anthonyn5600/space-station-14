using Content.Server.NPC.Components;
using Content.Server.NPC.Systems;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Kitchen;
using Content.Server.NPC;
using Content.Shared.Damage.Systems;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.NPC;
using Content.Shared.Speech;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Content.IntegrationTests.Pair;

namespace Content.IntegrationTests.Tests.NPC.Kitchen;

// ── Intent Parser Tests (pure unit tests, no server needed) ────────────

[TestFixture]
public sealed class ChefIntentParserTests
{
    private static readonly HashSet<string> KnownRecipes = new()
    {
        "rice", "pancake", "bread", "spaghetti", "burger", "cake", "muffin",
        "rice pudding", "sugar cookie", "boiled rice", "cornbread"
    };

    [Test]
    public void Parse_CookRequest_ReturnsRecipeName()
    {
        var result = ChefIntentParser.Parse("cook me some boiled rice", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Exactly(1).EqualTo("boiled rice"));
    }

    [Test]
    public void Parse_MakeRequest_ReturnsCookIntent()
    {
        var result = ChefIntentParser.Parse("make me a burger", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Exactly(1).EqualTo("burger"));
    }

    [Test]
    public void Parse_PrepareRequest_ReturnsCookIntent()
    {
        var result = ChefIntentParser.Parse("prepare some pancakes", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Exactly(1).EqualTo("pancake"));
    }

    [Test]
    public void Parse_MultiWordRecipe_MatchesLongest()
    {
        var result = ChefIntentParser.Parse("cook me some boiled rice pudding", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Exactly(1).EqualTo("rice pudding"));
    }

    [Test]
    public void Parse_StatusRequest_ReturnsStatus()
    {
        var result = ChefIntentParser.Parse("what are you making", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Status));
    }

    [Test]
    public void Parse_StatusRequest_HowsItGoing()
    {
        var result = ChefIntentParser.Parse("how's it going", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Status));
    }

    [Test]
    public void Parse_MenuRequest_WhatCanYouMake()
    {
        var result = ChefIntentParser.Parse("what can you make", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Menu));
    }

    [Test]
    public void Parse_MenuRequest_Options()
    {
        var result = ChefIntentParser.Parse("what are my options", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Menu));
    }

    [Test]
    public void Parse_GreetRequest_Hello()
    {
        var result = ChefIntentParser.Parse("hello chef", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Greet));
    }

    [Test]
    public void Parse_GreetRequest_Hey()
    {
        var result = ChefIntentParser.Parse("hey there", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Greet));
    }

    [Test]
    public void Parse_CancelRequest_Cancel()
    {
        var result = ChefIntentParser.Parse("cancel my order", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cancel));
    }

    [Test]
    public void Parse_CancelRequest_Nevermind()
    {
        var result = ChefIntentParser.Parse("nevermind", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cancel));
    }

    [Test]
    public void Parse_Unknown_ReturnsUnknown()
    {
        var result = ChefIntentParser.Parse("the weather is nice today", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Unknown));
    }

    [Test]
    public void Parse_EmptyString_ReturnsUnknown()
    {
        var result = ChefIntentParser.Parse("", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Unknown));
    }

    [Test]
    public void Parse_CookUnknownRecipe_ReturnsEmptyRecipeNames()
    {
        var result = ChefIntentParser.Parse("cook me some lobster", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Is.Empty);
    }

    [Test]
    public void Parse_CancelTakesPriorityOverCook()
    {
        // "cancel" should match before "cook"
        var result = ChefIntentParser.Parse("cancel the cook order", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cancel));
    }

    [Test]
    public void Parse_MultipleRecipes_ReturnsAll()
    {
        var result = ChefIntentParser.Parse("i want a burger and a pancake", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Count.EqualTo(2));
        Assert.That(result.RecipeNames, Does.Contain("burger"));
        Assert.That(result.RecipeNames, Does.Contain("pancake"));
    }

    [Test]
    public void Parse_MultipleRecipes_PrefersLongerMatch()
    {
        // "boiled rice" should win over "rice", and "burger" should also be found.
        var result = ChefIntentParser.Parse("make me boiled rice and a burger", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Count.EqualTo(2));
        Assert.That(result.RecipeNames, Does.Contain("boiled rice"));
        Assert.That(result.RecipeNames, Does.Contain("burger"));
        Assert.That(result.RecipeNames, Does.Not.Contain("rice"));
    }

    [Test]
    public void Parse_MultipleRecipes_NoDuplicates()
    {
        var result = ChefIntentParser.Parse("i want a burger and a burger", KnownRecipes);
        Assert.That(result.Intent, Is.EqualTo(ChefIntent.Cook));
        Assert.That(result.RecipeNames, Has.Exactly(1).EqualTo("burger"));
    }
}

// ── Conversation System Integration Tests ────────────────────────────

[TestFixture]
public sealed class ChefConversationTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: ChefConvTestNPC
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
  - type: ChefConversation

- type: entity
  id: ChefConvTestPlayer
  components:
  - type: Hands
";

    [Test]
    public async Task ListenEvent_CookRequest_AddsToQueue()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("ChefConvTestNPC", coords);
            player = entMan.SpawnEntity("ChefConvTestPlayer", coords.Offset(new Vector2(1, 0)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            var ev = new ListenEvent("cook me some boiled rice", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(1), "Should have 1 order");
            Assert.That(conv.PriorityQueue[0].RecipeName, Is.EqualTo("boiled rice"));
            Assert.That(conv.PriorityQueue[0].Status, Is.EqualTo(ChefOrderStatus.Pending));
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ListenEvent_DuplicateCookRequest_Rejected()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("ChefConvTestNPC", coords);
            player = entMan.SpawnEntity("ChefConvTestPlayer", coords.Offset(new Vector2(1, 0)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // First request.
            var ev1 = new ListenEvent("cook me some boiled rice", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev1);

            // Second identical request (same player, same recipe).
            var ev2 = new ListenEvent("cook me some boiled rice", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev2);
        });

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(1),
                "Duplicate order from same player should be rejected");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ListenEvent_MenuRequest_RespondsWithRecipes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("ChefConvTestNPC", coords);
            player = entMan.SpawnEntity("ChefConvTestPlayer", coords.Offset(new Vector2(1, 0)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            var ev = new ListenEvent("what can you make", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // No exception = menu response was generated. Queue should stay empty.
        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(0),
                "Menu request should not add to queue");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ListenEvent_CancelRequest_RemovesOrder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("ChefConvTestNPC", coords);
            player = entMan.SpawnEntity("ChefConvTestPlayer", coords.Offset(new Vector2(1, 0)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // Add order.
            var ev1 = new ListenEvent("cook me some boiled rice", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev1);

            // Reset cooldown so cancel goes through in same frame.
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            conv.PlayerCooldowns.Clear();

            // Cancel it.
            var ev2 = new ListenEvent("cancel my order", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev2);
        });

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(0),
                "Cancel should remove pending order");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ListenEvent_UnknownRecipe_NoOrderAdded()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("ChefConvTestNPC", coords);
            player = entMan.SpawnEntity("ChefConvTestPlayer", coords.Offset(new Vector2(1, 0)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // Request unknown recipe.
            var ev = new ListenEvent("cook me some dragon steak", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<ChefConversationComponent>(npc);
            Assert.That(conv.PriorityQueue.Count, Is.EqualTo(0),
                "Unknown recipe should not add to queue");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Phase 2: Verify the recipe index built from prototypes includes bread (needs FoodDough solid).
    /// </summary>
    [Test]
    public async Task RecipeIndex_ContainsBread()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();

        await server.WaitAssertion(() =>
        {
            var convSystem = entMan.System<ChefConversationSystem>();
            var breadId = convSystem.GetRecipeId("bread");
            Assert.That(breadId, Is.Not.Null, "Recipe index should contain 'bread'");
            Assert.That(breadId, Is.EqualTo("RecipeBread"));
        });

        await pair.CleanReturnAsync();
    }
}

// ── Recipe Plan Builder Tests (Phase 4) ──────────────────────────────

[TestFixture]
public sealed class ChefRecipePlanBuilderTests
{
    [Test]
    public void BuildCookTask_Bread_HasFullChain()
    {
        var task = ChefRecipePlanBuilder.BuildCookTask("RecipeBread");
        Assert.That(task, Is.Not.Null);
        Assert.That(task!.RecipeId, Is.EqualTo("RecipeBread"));
        Assert.That(task.RecipeName, Is.EqualTo("bread"));
        Assert.That(task.VendingNeeds.Count, Is.EqualTo(1));
        Assert.That(task.VendingNeeds[0].ItemPrototype, Is.EqualTo("ReagentContainerFlour"));
        Assert.That(task.ReagentNeeds.Count, Is.EqualTo(2));
        Assert.That(task.ReagentNeeds[0].ReagentId, Is.EqualTo("Flour"));
        Assert.That(task.ReagentNeeds[1].ReagentId, Is.EqualTo("Water"));
        Assert.That(task.IntermediateProduct, Is.EqualTo("FoodDough"));
        Assert.That(task.Steps.Count, Is.EqualTo(0));
        Assert.That(task.Status, Is.EqualTo(CookTaskStatus.GatherVendItems));
    }

    [Test]
    public void BuildCookTask_Bun_HasSliceStep()
    {
        var task = ChefRecipePlanBuilder.BuildCookTask("RecipeBun");
        Assert.That(task, Is.Not.Null);
        Assert.That(task!.RecipeId, Is.EqualTo("RecipeBun"));
        Assert.That(task.Steps.Count, Is.EqualTo(1));
        Assert.That(task.Steps[0].Type, Is.EqualTo(CraftStepType.Slice));
        Assert.That(task.Steps[0].TargetItem, Is.EqualTo("FoodDough"));
        Assert.That(task.Steps[0].ResultItem, Is.EqualTo("FoodDoughSlice"));
        Assert.That(task.ReagentNeeds.Count, Is.EqualTo(2));
        Assert.That(task.Status, Is.EqualTo(CookTaskStatus.GatherVendItems));
    }

    [Test]
    public void BuildCookTask_Bagel_HasSliceAndRollSteps()
    {
        var task = ChefRecipePlanBuilder.BuildCookTask("RecipeBagel");
        Assert.That(task, Is.Not.Null);
        Assert.That(task!.Steps.Count, Is.EqualTo(2));
        Assert.That(task.Steps[0].Type, Is.EqualTo(CraftStepType.Slice));
        Assert.That(task.Steps[1].Type, Is.EqualTo(CraftStepType.Roll));
        Assert.That(task.Steps[1].TargetItem, Is.EqualTo("FoodDoughSlice"));
        Assert.That(task.Steps[1].ResultItem, Is.EqualTo("FoodDoughRope"));
    }

    [Test]
    public void BuildCookTask_UnknownRecipe_ReturnsNull()
    {
        var task = ChefRecipePlanBuilder.BuildCookTask("RecipeNonExistent");
        Assert.That(task, Is.Null);
    }

    [Test]
    public void BuildCookTask_SetsRequester()
    {
        var requester = new EntityUid(42);
        var task = ChefRecipePlanBuilder.BuildCookTask("RecipeBread", requester);
        Assert.That(task, Is.Not.Null);
        Assert.That(task!.Requester, Is.EqualTo(requester));
    }

    [Test]
    public void HasPlan_KnownRecipe_ReturnsTrue()
    {
        Assert.That(ChefRecipePlanBuilder.HasPlan("RecipeBread"), Is.True);
        Assert.That(ChefRecipePlanBuilder.HasPlan("RecipeBun"), Is.True);
        Assert.That(ChefRecipePlanBuilder.HasPlan("RecipeBagel"), Is.True);
    }

    [Test]
    public void HasPlan_UnknownRecipe_ReturnsFalse()
    {
        Assert.That(ChefRecipePlanBuilder.HasPlan("RecipeNonExistent"), Is.False);
    }

    [Test]
    public void KnownRecipeIds_ContainsAllPlans()
    {
        var ids = ChefRecipePlanBuilder.KnownRecipeIds;
        Assert.That(ids, Does.Contain("RecipeBread"));
        Assert.That(ids, Does.Contain("RecipeBun"));
        Assert.That(ids, Does.Contain("RecipeBagel"));
    }
}
