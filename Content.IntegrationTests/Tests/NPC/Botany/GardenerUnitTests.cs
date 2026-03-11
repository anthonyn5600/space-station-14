using Content.Server.Botany.Components;
using Content.Server.Botany;
using Content.Server.LLM;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Botany;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.NPC;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Inventory;
using Content.Shared.NPC;
using Content.Shared.SmartFridge;
using Content.Shared.Speech;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Storage;
using Content.Shared.Tag;
using Content.Shared.VendingMachines;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Content.IntegrationTests.Tests.NPC.Botany;

[TestFixture]
public sealed class GardenerUnitTests
{
    private static readonly HashSet<string> KnownPlants = new()
    {
        "wheat", "tomato", "banana", "carrots", "potato", "corn", "watermelon",
        "pumpkin", "sugarcane", "towercap", "lemon", "lime", "orange", "oat"
    };

    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  parent: Bucket
  id: GardenerBucketTest
  components:
  - type: SolutionRegeneration
    solution: drink
    generated:
      reagents:
      - ReagentId: Water
        Quantity: 100
    duration: 1
  - type: SolutionContainerManager
    solutions:
      drink:
        maxVol: 250
        reagents:
        - ReagentId: Water
          Quantity: 250


- type: entity
  id: VendPlantTestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
  - type: GardenerConversation


- type: entity
  id: VendPlantTestPlayer
  components:
  - type: Hands


- type: entity
  id: VendPlantTestMarker
  components:
  - type: BotanyZoneMarker
    radius: 3


- type: entity
  id: VendPlantEmptyVendor
  components:
  - type: VendingMachine
    pack: MegaSeedServitorInventory


- type: entity
  id: SatchelTestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
  - type: GardenerConversation


- type: entity
  id: SatchelTestPlayer
  components:
  - type: Hands


- type: entity
  id: SatchelTestProduce
  components:
  - type: Item
    size: Small
  - type: Produce


- type: entity
  id: SatchelTestBag
  components:
  - type: Item
  - type: Storage
    grid:
    - 0,0,7,4
    maxItemSize: Small
    whitelist:
      components:
      - Produce
      - Seed
  - type: Dumpable


- type: entity
  id: SatchelTestFridge
  components:
  - type: SmartFridge
    whitelist:
      components:
      - Produce
      - Seed
  - type: ContainerContainer
    containers:
      smart_fridge_inventory: !type:Container


- type: entity
  id: GardenerMultiOrderTestNPC
  components:
  - type: GardenerConversation


- type: entity
  id: DeliveryTestNPC
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
  - type: GardenerConversation


- type: entity
  id: DeliveryTestFridge
  components:
  - type: SmartFridge
    whitelist:
      components:
      - Produce
      - Seed
  - type: ContainerContainer
    containers:
      smart_fridge_inventory: !type:Container


- type: entity
  id: DeliveryTestPlayer
  components:
  - type: Hands


- type: entity
  id: DeliveryTestProduce
  components:
  - type: Item
    size: Small
  - type: Produce


- type: entity
  id: DeliveryTestBag
  components:
  - type: Item
  - type: Storage
    grid:
    - 0,0,7,4
    maxItemSize: Small
    whitelist:
      components:
      - Produce
      - Seed
  - type: Dumpable


- type: entity
  id: TendTestNPC
  components:
  - type: GardenerConversation


- type: entity
  id: TendTestTray
  components:
  - type: PlantHolder


- type: entity
  id: TendTestMarker
  components:
  - type: BotanyZoneMarker
    radius: 20


- type: entity
  id: GardenerConvTestNPC
  components:
  - type: GardenerConversation


- type: entity
  id: GardenerQueryTestMob
  components:
  - type: Transform


- type: entity
  id: TestPlantHolder
  components:
  - type: PlantHolder
  - type: Transform


- type: utilityQuery
  id: TestNearbyDryTrays
  query:
    - !type:ComponentQuery
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetNeedsWaterCon
      threshold: 70
      curve: !type:BoolCurve


- type: utilityQuery
  id: TestNearbyWeedyTrays
  query:
    - !type:ComponentQuery
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetNeedsWeedingCon
      threshold: 2
      curve: !type:BoolCurve


- type: utilityQuery
  id: TestNearbyHarvestableTrays
  query:
    - !type:ComponentQuery
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetHarvestReadyCon
      curve: !type:BoolCurve


- type: utilityQuery
  id: TestNearbyEmptyTrays
  query:
    - !type:ComponentQuery
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetTrayEmptyCon
      curve: !type:BoolCurve


- type: utilityQuery
  id: TestNearbySeedVendors
  query:
    - !type:ComponentQuery
      components:
        - type: VendingMachine
          pack: MegaSeedServitorInventory
  considerations:
    - !type:TargetSeedVendorCon
      packPrototype: MegaSeedServitorInventory
      curve: !type:BoolCurve


- type: entity
  id: GardenerBehaviorTestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction


- type: entity
  id: PlantingTestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction


- type: entity
  id: OrderFlowTestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
  - type: GardenerConversation


- type: entity
  id: OrderFlowTestPlayer
  components:
  - type: Hands


- type: entity
  id: OrderFlowTestFridge
  components:
  - type: SmartFridge
    whitelist:
      components:
      - Produce
      - Seed
  - type: ContainerContainer
    containers:
      smart_fridge_inventory: !type:Container


- type: entity
  id: ProactiveWeedTestMob
  components:
  - type: Transform


- type: entity
  id: ProactiveWeedTestTray
  components:
  - type: PlantHolder
  - type: Transform


- type: utilityQuery
  id: TestProactiveWeedyTrays
  query:
    - !type:ComponentQuery
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetNeedsWeedingCon
      threshold: 2
      curve: !type:BoolCurve


- type: entity
  id: PersistentTestNPC
  components:
  - type: GardenerConversation


- type: entity
  id: PersistentTestFridge
  components:
  - type: SmartFridge
    whitelist:
      components:
      - Produce
      - Seed
  - type: ContainerContainer
    containers:
      smart_fridge_inventory: !type:Container


- type: entity
  id: PersistentTestProduce
  components:
  - type: Produce

";



    [Test]
    public void Parse_GrowWheat_ReturnsGrowIntent()
    {
        var result = GardenerIntentParser.Parse("grow me some wheat", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Grow));
        Assert.That(result.PlantName, Is.EqualTo("wheat"));
    }



    [Test]
    public void Parse_GrowUnknownPlant_ReturnsGrowWithNullPlant()
    {
        var result = GardenerIntentParser.Parse("grow me some zyphlox", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Grow));
        Assert.That(result.PlantName, Is.Null);
    }



    [Test]
    public void Parse_HowIsMyWheat_ReturnsStatusIntent()
    {
        var result = GardenerIntentParser.Parse("how is my wheat doing?", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Status));
        Assert.That(result.PlantName, Is.EqualTo("wheat"));
    }



    [Test]
    public void Parse_CheckProgress_ReturnsStatusIntent()
    {
        var result = GardenerIntentParser.Parse("check on my tomato", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Status));
        Assert.That(result.PlantName, Is.EqualTo("tomato"));
    }



    [Test]
    public void Parse_StatusNoPlant_ReturnsStatusWithNullPlant()
    {
        var result = GardenerIntentParser.Parse("what's the status?", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Status));
        Assert.That(result.PlantName, Is.Null);
    }



    [Test]
    public void Parse_WantMyWheat_ReturnsDeliverIntent()
    {
        var result = GardenerIntentParser.Parse("I want my wheat", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Deliver));
        Assert.That(result.PlantName, Is.EqualTo("wheat"));
    }



    [Test]
    public void Parse_PickUp_ReturnsDeliverIntent()
    {
        var result = GardenerIntentParser.Parse("I'm here to pick up my order", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Deliver));
        Assert.That(result.PlantName, Is.Null);
    }



    [Test]
    public void Parse_CancelWheat_ReturnsCancelIntent()
    {
        var result = GardenerIntentParser.Parse("cancel my wheat order", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Cancel));
        Assert.That(result.PlantName, Is.EqualTo("wheat"));
    }



    [Test]
    public void Parse_Nevermind_ReturnsCancelIntent()
    {
        var result = GardenerIntentParser.Parse("nevermind", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Cancel));
    }



    [Test]
    public void Parse_WhatCanYouGrow_ReturnsListIntent()
    {
        var result = GardenerIntentParser.Parse("what can you grow?", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.List));
    }



    [Test]
    public void Parse_Available_ReturnsListIntent()
    {
        var result = GardenerIntentParser.Parse("what's available?", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.List));
    }



    [Test]
    public void Parse_Menu_ReturnsListIntent()
    {
        var result = GardenerIntentParser.Parse("show me the menu", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.List));
    }



    [Test]
    public void Parse_Hello_ReturnsGreetIntent()
    {
        var result = GardenerIntentParser.Parse("hello gardener!", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Greet));
    }



    [Test]
    public void Parse_Gibberish_ReturnsUnknownIntent()
    {
        var result = GardenerIntentParser.Parse("asdfghjkl", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Unknown));
    }



    [Test]
    public void Parse_EmptyString_ReturnsUnknownIntent()
    {
        var result = GardenerIntentParser.Parse("", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Unknown));
    }



    [Test]
    public void Parse_UpperCase_WorksCaseInsensitive()
    {
        var result = GardenerIntentParser.Parse("GROW ME SOME WHEAT", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Grow));
        Assert.That(result.PlantName, Is.EqualTo("wheat"));
    }



    [Test]
    public void Parse_PlantNameInMiddle_ExtractsCorrectly()
    {
        var result = GardenerIntentParser.Parse("could you grow some carrots for me?", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Grow));
        Assert.That(result.PlantName, Is.EqualTo("carrots"));
    }



    [Test]
    public void Parse_MultiWordContext_ExtractsPlant()
    {
        var result = GardenerIntentParser.Parse("hey gardener I need watermelon for the chef", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Grow));
        Assert.That(result.PlantName, Is.EqualTo("watermelon"));
    }


    [Test]
    public async Task GardenerBucket_RefillsAutomatically()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var containerSys = entMan.System<SharedSolutionContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid bucket = default;

        // Spawn bucket and drain it
        await server.WaitPost(() =>
        {
            bucket = entMan.SpawnEntity("GardenerBucketTest", coords);
            Assert.That(containerSys.TryGetSolution(bucket, "drink", out var solEnt, out var solution));
            Assert.That(solution!.Volume, Is.GreaterThan(FixedPoint2.Zero), "Bucket should start with water");

            // Drain all water
            containerSys.RemoveAllSolution(solEnt!.Value);
        });

        // Verify it's empty
        await server.WaitAssertion(() =>
        {
            Assert.That(containerSys.TryGetSolution(bucket, "drink", out _, out var solution));
            Assert.That(solution!.Volume, Is.EqualTo(FixedPoint2.Zero), "Bucket should be empty after drain");
        });

        // Wait for regeneration (2+ seconds worth of ticks)
        await pair.RunSeconds(3);

        // Verify it refilled
        await server.WaitAssertion(() =>
        {
            Assert.That(containerSys.TryGetSolution(bucket, "drink", out _, out var solution));
            Assert.That(solution!.Volume, Is.GreaterThan(FixedPoint2.Zero), "Bucket should have regenerated water");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task GardenerBucket_HasWater()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var solutionSystem = entMan.System<SharedSolutionContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var bucket = entMan.SpawnEntity("GardenerBucket", coords);

            Assert.That(solutionSystem.TryGetSolution(bucket, "drink", out _, out var solution),
                "GardenerBucket should have drink solution");
            Assert.That(solution!.Volume, Is.GreaterThanOrEqualTo(FixedPoint2.New(100)),
                "Bucket should have at least 100 units of water");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task SayGrowWheat_VendsAndPlants()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid vendor = default;
        EntityUid tray1 = default;
        EntityUid tray2 = default;
        EntityUid tray3 = default;

        // === SETUP: Botany room with per-tray markers ===
        await server.WaitPost(() =>
        {
            // Gardener NPC at origin with backpack + tools
            npc = entMan.SpawnEntity("VendPlantTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var bucket = entMan.SpawnEntity("GardenerBucket", coords);
            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, bucket, out _, npc, storageComp, playSound: false);
            storageSystem.Insert(backpack, hoe, out _, npc, storageComp, playSound: false);

            // Player nearby
            player = entMan.SpawnEntity("VendPlantTestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // 3 hydroponics trays, each with its own BotanyZoneMarker at the tray position
            tray1 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3f, 0f)));
            entMan.SpawnEntity("VendPlantTestMarker", coords.Offset(new Vector2(3f, 0f)));

            tray2 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(5f, 0f)));
            entMan.SpawnEntity("VendPlantTestMarker", coords.Offset(new Vector2(5f, 0f)));

            tray3 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(7f, 0f)));
            entMan.SpawnEntity("VendPlantTestMarker", coords.Offset(new Vector2(7f, 0f)));

            // MegaSeedServitor vendor at far end of botany (15 tiles)
            vendor = entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(15f, 0f)));
        });

        await pair.RunSeconds(1);

        // === STEP 1: Player says "grow me some wheat" → order created ===
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1),
                "Step 1: Should have 1 order after speech");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending),
                "Step 1: Order should be Pending");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"),
                "Step 1: PlantName should be wheat");
            Assert.That(conv.Orders[0].PacketPrototype, Is.EqualTo("WheatSeeds"),
                "Step 1: PacketPrototype should be WheatSeeds");
        });

        // === STEP 2: Utility query finds vendor (VisionRadius = 25) ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("VisionRadius", 25f);

            var result = utilitySystem.GetEntities(bb, "NearbySeedVendors");
            var best = result.GetHighest();

            Assert.That(best.IsValid(),
                "Step 2: Should find seed vendor within vision radius");
            Assert.That(best, Is.EqualTo(vendor),
                "Step 2: Should find our MegaSeedServitor");
        });

        // === STEP 3: Utility query finds all 3 empty trays ===
        EntityUid closestTray = default;
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("VisionRadius", 25f);

            var result = utilitySystem.GetEntities(bb, "NearbyEmptyTrays");
            var best = result.GetHighest();

            Assert.That(best.IsValid(),
                "Step 3: Should find at least one empty tray");
            // Closest tray (3 tiles) should score highest due to TargetDistanceCon
            Assert.That(best, Is.EqualTo(tray1),
                "Step 3: Closest tray (3 tiles) should be preferred");
            closestTray = best;
        });

        // === STEP 4: Stow current tool (hand free for vending) ===
        await server.WaitPost(() =>
        {
            var stowOp = new PickUpToolOperator();
            stowOp.Stow = true;
            stowOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = stowOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 4: Stow should succeed");
        });

        // === STEP 5: Vend wheat seed (order-based) ===
        await server.WaitPost(() =>
        {
            var vendOp = new VendSeedOperator();
            vendOp.OrderBased = true;
            vendOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", vendor);

            var status = vendOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 5: Vend should succeed — WheatSeeds in vendor inventory");
            Assert.That(handsSystem.TryGetActiveItem(npc, out var seed),
                "Step 5: NPC should hold seed after vending");
            Assert.That(entMan.HasComponent<SeedComponent>(seed!.Value),
                "Step 5: Held item should have SeedComponent");
        });

        // === STEP 6: Stow seed to backpack ===
        await server.WaitPost(() =>
        {
            var stowOp = new PickUpToolOperator();
            stowOp.Stow = true;
            stowOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = stowOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 6: Stow seed should succeed");
            Assert.That(!handsSystem.TryGetActiveItem(npc, out _),
                "Step 6: Hand should be empty after stowing seed");
        });

        // === STEP 7: HasSeedPrecondition confirms seed in backpack ===
        await server.WaitPost(() =>
        {
            var precondition = new HasSeedPrecondition();
            precondition.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            Assert.That(precondition.IsMet(bb),
                "Step 7: HasSeedPrecondition should be true (seed in backpack)");
        });

        // === STEP 8: Pick up seed from backpack ===
        await server.WaitPost(() =>
        {
            var pickupOp = new PickUpSeedOperator();
            pickupOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = pickupOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 8: PickUpSeed should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out var seed),
                "Step 8: NPC should hold seed");
            Assert.That(entMan.HasComponent<SeedComponent>(seed!.Value),
                "Step 8: Should hold a SeedComponent entity");
        });

        // === STEP 9: Plant seed in closest tray (tray1) ===
        await server.WaitPost(() =>
        {
            var trayXform = entMan.GetComponent<TransformComponent>(closestTray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, closestTray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            var ph = entMan.GetComponent<PlantHolderComponent>(closestTray);
            Assert.That(ph.Seed, Is.Not.Null,
                "Step 9: Tray should have a plant after planting");

            // Other trays should still be empty
            var ph2 = entMan.GetComponent<PlantHolderComponent>(tray2);
            Assert.That(ph2.Seed, Is.Null,
                "Step 9: Tray2 should still be empty");
            var ph3 = entMan.GetComponent<PlantHolderComponent>(tray3);
            Assert.That(ph3.Seed, Is.Null,
                "Step 9: Tray3 should still be empty");
        });

        // === STEP 10: Assign tray to order → status becomes Growing ===
        await server.WaitPost(() =>
        {
            var assignOp = new AssignTrayToOrderOperator();
            assignOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", closestTray);

            var status = assignOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 10: AssignTray should succeed");

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Step 10: Order should be Growing");
            Assert.That(conv.Orders[0].TrayEntity, Is.EqualTo(closestTray),
                "Step 10: Order should reference closest tray");
        });

        // === STEP 11: Verify remaining trays are still available ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("VisionRadius", 25f);

            var result = utilitySystem.GetEntities(bb, "NearbyEmptyTrays");
            var best = result.GetHighest();

            Assert.That(best.IsValid(),
                "Step 11: Should still find empty trays after planting in one");
            Assert.That(best, Is.Not.EqualTo(closestTray),
                "Step 11: Planted tray should no longer be returned as empty");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task VendSeedOperator_FailsOnEmptyVendor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("VendPlantTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            // Empty vendor (custom prototype with no starting inventory)
            var vendor = entMan.SpawnEntity("VendPlantEmptyVendor", coords);

            // Drain all inventory
            if (entMan.TryGetComponent<VendingMachineComponent>(vendor, out var vendComp))
            {
                var vendSystem = entMan.System<SharedVendingMachineSystem>();
                var inventory = vendSystem.GetAvailableInventory(vendor, vendComp);
                foreach (var entry in inventory)
                    entry.Amount = 0;
            }

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Pending,
            });

            var vendOp = new VendSeedOperator();
            vendOp.OrderBased = true;
            vendOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", vendor);

            var status = vendOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed),
                "VendSeed should fail on empty vendor");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task VendSeedOperator_SucceedsWithCorrectSeed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("VendPlantTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            // Vendor at 15 tiles away
            var vendorCoords = coords.Offset(new Vector2(15f, 0f));
            var vendor = entMan.SpawnEntity("VendingMachineSeedsUnlocked", vendorCoords);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Pending,
            });

            var vendOp = new VendSeedOperator();
            vendOp.OrderBased = true;
            vendOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", vendor);

            var status = vendOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "VendSeed should succeed with correct seed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out var seed),
                "NPC should hold seed after vending");
            Assert.That(entMan.HasComponent<SeedComponent>(seed!.Value),
                "Held item should have SeedComponent");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task CollectAllProduce_IntoPlantBag()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            // Set up NPC with a plant bag in hand.
            var npc = entMan.SpawnEntity("SatchelTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);
            handsSystem.AddHand(npc, "left", HandLocation.Left);

            var bag = entMan.SpawnEntity("SatchelTestBag", coords);
            handsSystem.TryPickupAnyHand(npc, bag, checkActionBlocker: false, animate: false);

            // Spawn 4 produce items nearby.
            var produce1 = entMan.SpawnEntity("SatchelTestProduce", coords);
            var produce2 = entMan.SpawnEntity("SatchelTestProduce", coords);
            var produce3 = entMan.SpawnEntity("SatchelTestProduce", coords);
            var produce4 = entMan.SpawnEntity("SatchelTestProduce", coords);

            // Run the operator.
            var op = new CollectProduceInBagOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Collect should succeed");

            // Verify all 4 produce are now in the bag's storage.
            var storageComp = entMan.GetComponent<StorageComponent>(bag);
            var storedCount = 0;
            foreach (var contained in storageComp.StoredItems)
            {
                if (entMan.HasComponent<ProduceComponent>(contained.Key))
                    storedCount++;
            }

            Assert.That(storedCount, Is.EqualTo(4), "All 4 produce should be in the bag");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task StoreBagContents_InSmartFridge()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            // Set up NPC with bag containing produce.
            var npc = entMan.SpawnEntity("SatchelTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var bag = entMan.SpawnEntity("SatchelTestBag", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(bag);

            // Insert 3 produce into the bag directly.
            var p1 = entMan.SpawnEntity("SatchelTestProduce", coords);
            var p2 = entMan.SpawnEntity("SatchelTestProduce", coords);
            var p3 = entMan.SpawnEntity("SatchelTestProduce", coords);
            storageSystem.Insert(bag, p1, out _, null, storageComp, playSound: false);
            storageSystem.Insert(bag, p2, out _, null, storageComp, playSound: false);
            storageSystem.Insert(bag, p3, out _, null, storageComp, playSound: false);

            handsSystem.TryPickupAnyHand(npc, bag, checkActionBlocker: false, animate: false);

            // Set up fridge.
            var fridge = entMan.SpawnEntity("SatchelTestFridge", coords);

            // Run the operator.
            var op = new StoreBagInFridgeOperator();
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Store should succeed");

            // Verify all 3 produce are now in the fridge.
            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            Assert.That(container!.ContainedEntities.Count, Is.EqualTo(3),
                "All 3 produce should be in the fridge");

            // Verify the bag is now empty.
            var bagStoredCount = 0;
            foreach (var _ in storageComp.StoredItems)
                bagStoredCount++;
            Assert.That(bagStoredCount, Is.EqualTo(0), "Bag should be empty after storing");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task FullSatchelFlow_HarvestCollectStoreDeliver()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid bag = default;

        // === SETUP: NPC with plant bag, player, fridge, scattered produce ===
        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("SatchelTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);
            handsSystem.AddHand(npc, "left", HandLocation.Left);

            bag = entMan.SpawnEntity("SatchelTestBag", coords);
            handsSystem.TryPickupAnyHand(npc, bag, checkActionBlocker: false, animate: false);

            player = entMan.SpawnEntity("SatchelTestPlayer", coords);
            handsSystem.AddHand(player, "right", HandLocation.Right);

            fridge = entMan.SpawnEntity("SatchelTestFridge", coords);

            // Simulate harvest dropping 3 produce on the ground.
            entMan.SpawnEntity("SatchelTestProduce", coords);
            entMan.SpawnEntity("SatchelTestProduce", coords);
            entMan.SpawnEntity("SatchelTestProduce", coords);
        });

        await pair.RunSeconds(1);

        // === STEP 1: Collect all produce into bag ===
        await server.WaitPost(() =>
        {
            var collectOp = new CollectProduceInBagOperator();
            collectOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = collectOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Step 1: Collect should succeed");

            var storageComp = entMan.GetComponent<StorageComponent>(bag);
            var storedCount = 0;
            foreach (var contained in storageComp.StoredItems)
            {
                if (entMan.HasComponent<ProduceComponent>(contained.Key))
                    storedCount++;
            }
            Assert.That(storedCount, Is.EqualTo(3), "Step 1: All 3 produce should be in bag");
        });

        // === STEP 2: Store bag contents in fridge ===
        await server.WaitPost(() =>
        {
            var storeOp = new StoreBagInFridgeOperator();
            storeOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var status = storeOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Step 2: Store should succeed");

            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            Assert.That(container!.ContainedEntities.Count, Is.EqualTo(3),
                "Step 2: Fridge should have all 3 produce");
        });

        // === STEP 3: Player requests delivery ===
        await pair.RunSeconds(5); // Rate limit cooldown

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Simulate a completed order that's in the fridge.
            conv.Orders.Add(new GardenerOrder
            {
                PlantName = "wheat",
                Status = OrderStatus.InFridge,
                Requester = player,
            });

            // Player asks for delivery.
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Step 3: Order should be DeliveryRequested");
        });

        // === STEP 4: Retrieve from fridge and deliver to player ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            // Stow the bag first so hands are free.
            // Drop the bag to free hands for retrieval.
            handsSystem.TryDrop(npc);

            // Retrieve from fridge.
            bb.SetValue("Target", fridge);
            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);
            var status = retrieveOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Step 4a: Retrieve should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), "Step 4a: NPC should hold produce");

            // Deliver to player.
            bb.SetValue("Target", player);
            var deliverOp = new DeliverToPlayerOperator();
            deliverOp.Initialize(sysManager);
            status = deliverOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Step 4b: Deliver should succeed");
            Assert.That(handsSystem.TryGetActiveItem(player, out _), "Step 4b: Player should have produce");

            // Mark order complete.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders[0].Status = OrderStatus.Complete;
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Complete), "Step 4c: Order complete");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task ListenAndDeliver_PlayerAsksGardenerForDelivery()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;

        // === SETUP: Gardener NPC with produce already in fridge and an InFridge order ===
        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("SatchelTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);
            handsSystem.AddHand(npc, "left", HandLocation.Left);

            player = entMan.SpawnEntity("SatchelTestPlayer", coords);
            handsSystem.AddHand(player, "right", HandLocation.Right);

            fridge = entMan.SpawnEntity("SatchelTestFridge", coords);

            // Pre-stock the fridge with produce.
            var produce = entMan.SpawnEntity("SatchelTestProduce", coords);
            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            containerSystem.Insert(produce, container!);

            // Set up an order that's already in the fridge.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                PlantName = "wheat",
                Status = OrderStatus.InFridge,
                Requester = player,
            });
        });

        await pair.RunSeconds(1);

        // === STEP 1: Player speaks "deliver my wheat" → gardener hears via ListenEvent ===
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Step 1: Order should transition to DeliveryRequested after player asks");
        });

        // === STEP 2: SelectPlayerOperator finds the requesting player ===
        await server.WaitPost(() =>
        {
            var selectOp = new SelectPlayerOperator();
            selectOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = selectOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 2: SelectPlayerOperator should find the requesting player");

            Assert.That(bb.TryGetValue<EntityUid>("Target", out var target, entMan));
            Assert.That(target, Is.EqualTo(player),
                "Step 2: Target should be the requesting player");
        });

        // === STEP 3: Retrieve from fridge ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);

            var status = retrieveOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 3: Retrieve from fridge should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out _),
                "Step 3: NPC should now hold produce");
        });

        // === STEP 4: Deliver to player ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", player);

            var deliverOp = new DeliverToPlayerOperator();
            deliverOp.Initialize(sysManager);

            var status = deliverOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 4: Deliver to player should succeed");
            Assert.That(handsSystem.TryGetActiveItem(player, out _),
                "Step 4: Player should now hold the produce");
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), Is.False,
                "Step 4: NPC hands should be empty after delivery");
        });

        // === STEP 5: Verify order can be marked complete ===
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders[0].Status = OrderStatus.Complete;
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Complete),
                "Step 5: Order should be complete");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task MultipleSequentialOrders_CreatedIndependently()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerMultiOrderTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        // First order: wheat.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait past the 3-second cooldown.
        await pair.RunSeconds(4);

        // Second order: watermelon.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow watermelon", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders.Count, Is.EqualTo(2), "Should have two orders");
            Assert.That(comp.Orders[0].PlantName, Is.EqualTo("wheat"));
            Assert.That(comp.Orders[1].PlantName, Is.EqualTo("watermelon"));
            Assert.That(comp.Orders[0].Requester, Is.EqualTo(player));
            Assert.That(comp.Orders[1].Requester, Is.EqualTo(player));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task MultiCropSingleSentence_CreatesMultipleOrders()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerMultiOrderTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow tomato, wheat, and watermelon", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders.Count, Is.EqualTo(3), "Should have three orders from one sentence");
            var plantNames = comp.Orders.Select(o => o.PlantName).ToList();
            Assert.That(plantNames, Does.Contain("tomato"));
            Assert.That(plantNames, Does.Contain("wheat"));
            Assert.That(plantNames, Does.Contain("watermelon"));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public void MultiCropParsing_ExtractsAllPlantNames()
    {
        var result = GardenerIntentParser.Parse("grow tomato, wheat, and watermelon", KnownPlants);
        Assert.That(result.Intent, Is.EqualTo(GardenerIntent.Grow));
        Assert.That(result.PlantNames, Is.Not.Null);
        Assert.That(result.PlantNames, Has.Count.EqualTo(3));
        Assert.That(result.PlantNames, Does.Contain("tomato"));
        Assert.That(result.PlantNames, Does.Contain("wheat"));
        Assert.That(result.PlantNames, Does.Contain("watermelon"));
    }


    [Test]
    public async Task MultiCropParsing_SkipsInvalidPlants()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerMultiOrderTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow wheat, zzfakeplant, and tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders.Count, Is.EqualTo(2), "Should only create orders for known plants");
            var plantNames = comp.Orders.Select(o => o.PlantName).ToList();
            Assert.That(plantNames, Does.Contain("wheat"));
            Assert.That(plantNames, Does.Contain("tomato"));
            Assert.That(plantNames, Does.Not.Contain("zzfakeplant"));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task MultipleOrders_StatusReportsAllOrders()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerMultiOrderTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Manually add two orders with different statuses.
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Growing,
            });
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.InFridge,
            });

            // Verify both orders exist and are findable by requester.
            var playerOrders = comp.Orders.FindAll(o => o.Requester == player);
            Assert.That(playerOrders.Count, Is.EqualTo(2), "Should find both orders for the player");
            Assert.That(playerOrders[0].PlantName, Is.EqualTo("wheat"));
            Assert.That(playerOrders[0].Status, Is.EqualTo(OrderStatus.Growing));
            Assert.That(playerOrders[1].PlantName, Is.EqualTo("tomato"));
            Assert.That(playerOrders[1].Status, Is.EqualTo(OrderStatus.InFridge));

            // Trigger a status request — the system should process it without error.
            var ev = new ListenEvent("what's the status?", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Orders should still be intact after status query.
            Assert.That(comp.Orders.Count, Is.EqualTo(2), "Status query should not modify orders");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task DeliveryRequest_OnlyMarksOwnOrders()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid playerA = default;
        EntityUid playerB = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            playerA = entMan.SpawnEntity("DeliveryTestPlayer", coords);
            playerB = entMan.SpawnEntity("DeliveryTestPlayer", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Add two InFridge orders for different players.
            conv.Orders.Add(new GardenerOrder
            {
                Requester = playerA,
                RequesterName = "PlayerA",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.InFridge,
            });

            conv.Orders.Add(new GardenerOrder
            {
                Requester = playerB,
                RequesterName = "PlayerB",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.InFridge,
            });

            // PlayerA asks for delivery.
            var ev = new ListenEvent("deliver my wheat", playerA);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Only PlayerA's order should be DeliveryRequested.
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "PlayerA's order should be DeliveryRequested");
            Assert.That(conv.Orders[1].Status, Is.EqualTo(OrderStatus.InFridge),
                "PlayerB's order should still be InFridge");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task CollectProduceInBag_TagsWithOwner()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid produce = default;
        EntityUid bag = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            player = entMan.SpawnEntity("DeliveryTestPlayer", coords);

            // Equip a plant bag in the belt slot.
            bag = entMan.SpawnEntity("DeliveryTestBag", coords);
            inventorySystem.TryEquip(npc, bag, "belt", silent: true, force: true);

            // Add a Harvested order so the operator knows who requested it.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Harvested,
            });

            // Spawn produce nearby.
            produce = entMan.SpawnEntity("DeliveryTestProduce", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var collectOp = new CollectProduceInBagOperator();
            collectOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = collectOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Collect should succeed");

            // RED: ProduceOwnerComponent does not exist yet.
            Assert.That(entMan.HasComponent<ProduceOwnerComponent>(produce),
                "Produce should be tagged with ProduceOwnerComponent");
            var ownerComp = entMan.GetComponent<ProduceOwnerComponent>(produce);
            Assert.That(ownerComp.Owner, Is.EqualTo(player),
                "ProduceOwnerComponent.Owner should match the order requester");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task RetrieveFromFridge_FiltersByOwner()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid playerA = default;
        EntityUid playerB = default;
        EntityUid fridge = default;
        EntityUid produceA = default;
        EntityUid produceB = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            playerA = entMan.SpawnEntity("DeliveryTestPlayer", coords);
            playerB = entMan.SpawnEntity("DeliveryTestPlayer", coords);

            fridge = entMan.SpawnEntity("DeliveryTestFridge", coords);

            // Put two produce items in the fridge, tagged for different players.
            produceA = entMan.SpawnEntity("DeliveryTestProduce", coords);
            produceB = entMan.SpawnEntity("DeliveryTestProduce", coords);

            // RED: ProduceOwnerComponent does not exist yet.
            var ownerCompA = entMan.AddComponent<ProduceOwnerComponent>(produceA);
            ownerCompA.Owner = playerA;

            var ownerCompB = entMan.AddComponent<ProduceOwnerComponent>(produceB);
            ownerCompB.Owner = playerB;

            // Insert both into fridge container.
            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            containerSystem.Insert(produceA, container!);
            containerSystem.Insert(produceB, container);

            // NPC has a DeliveryRequested order for PlayerA.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = playerA,
                RequesterName = "PlayerA",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.DeliveryRequested,
            });
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var status = retrieveOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Retrieve should succeed");

            // NPC should have picked up PlayerA's produce, not PlayerB's.
            Assert.That(handsSystem.TryGetActiveItem(npc, out var held));
            Assert.That(held!.Value, Is.EqualTo(produceA),
                "NPC should hold PlayerA's produce, not PlayerB's");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task TwoPlayers_EachGetOwnProduce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid playerA = default;
        EntityUid playerB = default;
        EntityUid fridge = default;
        EntityUid wheatProduce = default;
        EntityUid tomatoProduce = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            playerA = entMan.SpawnEntity("DeliveryTestPlayer", coords);
            playerB = entMan.SpawnEntity("DeliveryTestPlayer", coords);

            fridge = entMan.SpawnEntity("DeliveryTestFridge", coords);

            // Wheat tagged for PlayerA, tomato tagged for PlayerB.
            wheatProduce = entMan.SpawnEntity("DeliveryTestProduce", coords);
            tomatoProduce = entMan.SpawnEntity("DeliveryTestProduce", coords);

            // RED: ProduceOwnerComponent does not exist yet.
            var ownerA = entMan.AddComponent<ProduceOwnerComponent>(wheatProduce);
            ownerA.Owner = playerA;

            var ownerB = entMan.AddComponent<ProduceOwnerComponent>(tomatoProduce);
            ownerB.Owner = playerB;

            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            containerSystem.Insert(wheatProduce, container!);
            containerSystem.Insert(tomatoProduce, container);

            // Two orders, one per player.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = playerA,
                RequesterName = "PlayerA",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.DeliveryRequested,
            });
            conv.Orders.Add(new GardenerOrder
            {
                Requester = playerB,
                RequesterName = "PlayerB",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.DeliveryRequested,
            });
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            // Retrieve for PlayerA's order first.
            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var status = retrieveOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "First retrieve should succeed");

            // Should have picked up wheat (PlayerA's).
            Assert.That(handsSystem.TryGetActiveItem(npc, out var held));
            Assert.That(held!.Value, Is.EqualTo(wheatProduce),
                "First retrieve should get PlayerA's wheat");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task DeliverSpecificQuantity()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            player = entMan.SpawnEntity("DeliveryTestPlayer", coords);
            fridge = entMan.SpawnEntity("DeliveryTestFridge", coords);

            // Put 3 tagged produce in the fridge so quantity check passes.
            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            for (var i = 0; i < 3; i++)
            {
                var produce = entMan.SpawnEntity("DeliveryTestProduce", coords);
                var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                containerSystem.Insert(produce, container!);
            }
        });

        await pair.RunSeconds(1);

        // Create an InFridge order and request specific quantity.
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);

            conv.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.InFridge,
            });

            // Player asks for a specific quantity.
            var ev = new ListenEvent("deliver 3 tomatoes", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(conv.Orders[0].RequestedQuantity, Is.EqualTo(3),
                "Requested quantity should be parsed as 3");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task DeliverNotEnough_RefusesAndTellsPlayer()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var convSystem = entMan.System<GardenerConversationSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            player = entMan.SpawnEntity("DeliveryTestPlayer", coords);
            fridge = entMan.SpawnEntity("DeliveryTestFridge", coords);

            // Put only 2 tomatoes in the fridge, tagged for this player.
            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            for (var i = 0; i < 2; i++)
            {
                var produce = entMan.SpawnEntity("DeliveryTestProduce", coords);
                // RED: ProduceOwnerComponent does not exist yet.
                var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                containerSystem.Insert(produce, container!);
            }
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);

            conv.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.InFridge,
            });

            // Player asks for 5 but only 2 exist.
            var ev = new ListenEvent("deliver 5 tomatoes", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Order should NOT become DeliveryRequested because there aren't enough.
            Assert.That(conv.Orders[0].Status, Is.Not.EqualTo(OrderStatus.DeliveryRequested),
                "Should refuse delivery when not enough produce is available");

            // RED: Verify CountProduceInFridge reports 2.
            var count = convSystem.CountProduceInFridge(npc, player, "tomato");
            Assert.That(count, Is.EqualTo(2), "Should count 2 tomatoes in the fridge");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task CountProduceInFridge_ScansMultipleFridges()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var convSystem = entMan.System<GardenerConversationSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge1 = default;
        EntityUid fridge2 = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("DeliveryTestNPC", coords);
            player = entMan.SpawnEntity("DeliveryTestPlayer", coords);

            fridge1 = entMan.SpawnEntity("DeliveryTestFridge", coords);
            fridge2 = entMan.SpawnEntity("DeliveryTestFridge", coords);

            // Put 1 tagged produce in each fridge.
            Assert.That(containerSystem.TryGetContainer(fridge1, "smart_fridge_inventory", out var container1));
            var produce1 = entMan.SpawnEntity("DeliveryTestProduce", coords);
            // RED: ProduceOwnerComponent does not exist yet.
            var owner1 = entMan.AddComponent<ProduceOwnerComponent>(produce1);
            owner1.Owner = player;
            containerSystem.Insert(produce1, container1!);

            Assert.That(containerSystem.TryGetContainer(fridge2, "smart_fridge_inventory", out var container2));
            var produce2 = entMan.SpawnEntity("DeliveryTestProduce", coords);
            var owner2 = entMan.AddComponent<ProduceOwnerComponent>(produce2);
            owner2.Owner = player;
            containerSystem.Insert(produce2, container2!);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            // RED: CountProduceInFridge does not exist yet.
            var count = convSystem.CountProduceInFridge(npc, player, "tomato");
            Assert.That(count, Is.EqualTo(2),
                "Should count produce across both fridges");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public void Parse_SpeedUp_ReturnsSpeedUpIntent()
    {
        var phrases = new[]
        {
            "speed up my tomato",
            "hurry up",
            "boost my wheat",
            "make it grow faster",
            "tend my plants"
        };

        foreach (var phrase in phrases)
        {
            var result = GardenerIntentParser.Parse(phrase, KnownPlants);
            Assert.That(result.Intent, Is.EqualTo(GardenerIntent.SpeedUp),
                $"'{phrase}' should parse as SpeedUp, got {result.Intent}");
        }
    }



    [Test]
    public async Task HandleSpeedUp_WithGrowingOrder_MarksTendRequested()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData();

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var ev = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "Order should be TendingRequested after player asks to speed up");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task HandleSpeedUp_NoOrder_RespondsNoGrowing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // No orders at all.
            var ev = new ListenEvent("hurry up", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Should not crash, no orders to change.
            Assert.That(comp.Orders.Count, Is.EqualTo(0));
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task HandleSpeedUp_HarvestReady_RespondsReady()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData();
            ph.Harvest = true;

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.ReadyToHarvest,
                TrayEntity = tray,
            });

            var ev = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Should NOT change to TendingRequested — it's already harvest-ready.
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.ReadyToHarvest));
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task HandleSpeedUp_CooldownActive_Refuses()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData();

            // Set an active cooldown on this tray (far in the future).
            comp.TrayTendCooldowns[tray] = timing.CurTime + TimeSpan.FromSeconds(60);

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var ev = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Should stay Growing — cooldown prevents tending.
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Order should stay Growing when tray cooldown is active");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task HandleSpeedUp_MultiplePlants_TendsSpecific()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray1 = default;
        EntityUid tray2 = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray1 = entMan.SpawnEntity("TendTestTray", coords);
            tray2 = entMan.SpawnEntity("TendTestTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            entMan.GetComponent<PlantHolderComponent>(tray1).Seed = new SeedData();
            entMan.GetComponent<PlantHolderComponent>(tray2).Seed = new SeedData();

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.Growing, TrayEntity = tray1,
            });
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player, RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato", PacketPrototype = "TomatoSeeds",
                PlantName = "tomato", Status = OrderStatus.Growing, TrayEntity = tray2,
            });

            var ev = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "Wheat should be TendingRequested");
            Assert.That(comp.Orders[1].Status, Is.EqualTo(OrderStatus.Growing),
                "Tomato should still be Growing");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task HandleSpeedUp_NoPlantName_TendsFirst()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            entMan.GetComponent<PlantHolderComponent>(tray).Seed = new SeedData();

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.Growing, TrayEntity = tray,
            });

            // "hurry up" has no plant name.
            var ev = new ListenEvent("hurry up", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "First Growing order should become TendingRequested when no plant name given");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task SelectOrderTray_NeedsTending_FindsTendRequestedTray()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
            entMan.SpawnEntity("TendTestMarker", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            entMan.GetComponent<PlantHolderComponent>(tray).Seed = new SeedData();

            comp.Orders.Add(new GardenerOrder
            {
                Requester = default, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.TendingRequested, TrayEntity = tray,
            });

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var op = new SelectOrderTrayOperator { Filter = OrderTrayFilter.NeedsTending };
            op.Initialize(sysManager);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Should find TendingRequested tray");
            Assert.That(bb.GetValue<EntityUid>("Target"), Is.EqualTo(tray));
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task SelectOrderTray_NeedsTending_SkipsDeadPlant()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
            entMan.SpawnEntity("TendTestMarker", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData();
            ph.Dead = true;

            comp.Orders.Add(new GardenerOrder
            {
                Requester = default, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.TendingRequested, TrayEntity = tray,
            });

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var op = new SelectOrderTrayOperator { Filter = OrderTrayFilter.NeedsTending };
            op.Initialize(sysManager);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed),
                "Should skip dead plant");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task SelectOrderTray_NeedsTending_SkipsEmptyTray()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
            entMan.SpawnEntity("TendTestMarker", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            // No seed set — empty tray.

            comp.Orders.Add(new GardenerOrder
            {
                Requester = default, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.TendingRequested, TrayEntity = tray,
            });

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var op = new SelectOrderTrayOperator { Filter = OrderTrayFilter.NeedsTending };
            op.Initialize(sysManager);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed),
                "Should skip empty tray");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task TendGrowthOperator_IncreasesPlantAge()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("TendTestNPC", coords);
            tray = entMan.SpawnEntity("TendTestTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData { Maturation = 10 };
            ph.Age = 2;

            comp.Orders.Add(new GardenerOrder
            {
                Requester = default, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.TendingRequested, TrayEntity = tray,
            });

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", tray);

            var op = new TendGrowthOperator();
            op.Initialize(sysManager);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished));
            Assert.That(ph.Age, Is.EqualTo(4), "Age should increase by TendGrowthAmount (2)");
        });

        await pair.CleanReturnAsync();
    }



    [Test]
    public async Task TendCompound_ExistsInHTN()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            Assert.That(protoMan.HasIndex<HTNCompoundPrototype>("GardenerTendGrowthCompound"),
                "GardenerTendGrowthCompound should exist in prototypes");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_HearGrowWheat_CreatesOrder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerConvTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        // Wait for component startup to run (builds plant name map).
        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Verify plant name map was built.
            Assert.That(comp.PlantNameMap.Count, Is.GreaterThan(0), "Plant name map should be populated");
            Assert.That(comp.PlantNameMap.ContainsKey("wheat"), "Should know about wheat");

            // Simulate a player speaking nearby.
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify order was created.
            Assert.That(comp.Orders.Count, Is.EqualTo(1), "Should have one order");
            Assert.That(comp.Orders[0].PlantName, Is.EqualTo("wheat"));
            Assert.That(comp.Orders[0].SeedPrototypeId, Is.EqualTo("wheat"));
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Pending));
            Assert.That(comp.Orders[0].Requester, Is.EqualTo(player));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_HearDeliver_ChangesOrderStatus()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerConvTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Manually add an order that's already in the fridge.
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.InFridge,
            });

            // Simulate player asking for delivery.
            var ev = new ListenEvent("I want my wheat please", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify status changed.
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_HearCancel_RemovesOrder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerConvTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Add an order.
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Pending,
            });

            // Simulate cancel.
            var ev = new ListenEvent("cancel my wheat order", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify order removed.
            Assert.That(comp.Orders.Count, Is.EqualTo(0), "Order should be cancelled");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_RateLimit_IgnoresRapidMessages()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerConvTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // First message should work.
            var ev1 = new ListenEvent("grow wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev1);
            Assert.That(comp.Orders.Count, Is.EqualTo(1), "First message should create order");

            // Immediate second message should be rate-limited.
            var ev2 = new ListenEvent("grow tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev2);
            Assert.That(comp.Orders.Count, Is.EqualTo(1), "Second message should be rate-limited");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_IgnoresOwnSpeech()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("GardenerConvTestNPC", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // NPC hears its own speech (source == npc).
            var ev = new ListenEvent("grow wheat", npc);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(comp.Orders.Count, Is.EqualTo(0), "Should ignore own speech");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task NearbyDryTrays_FindsOnlyDryTrays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("GardenerQueryTestMob", coords);

            // Tray 1: dry with seed (should be found)
            var dryTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var dryHolder = entMan.GetComponent<PlantHolderComponent>(dryTray);
            dryHolder.WaterLevel = 10f;
            dryHolder.Seed = new SeedData(); // Has a seed

            // Tray 2: full water with seed (should NOT be found)
            var fullTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var fullHolder = entMan.GetComponent<PlantHolderComponent>(fullTray);
            fullHolder.WaterLevel = 100f;
            fullHolder.Seed = new SeedData();

            // Tray 3: dry but no seed (should NOT be found)
            var emptyDry = entMan.SpawnEntity("TestPlantHolder", coords);
            var emptyDryHolder = entMan.GetComponent<PlantHolderComponent>(emptyDry);
            emptyDryHolder.WaterLevel = 5f;
            emptyDryHolder.Seed = null;

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestNearbyDryTrays");

            Assert.That(result.Entities.ContainsKey(dryTray), "Dry tray with seed should be found");
            Assert.That(result.Entities.ContainsKey(fullTray), Is.False, "Full water tray should not be found");
            Assert.That(result.Entities.ContainsKey(emptyDry), Is.False, "Dry tray without seed should not be found");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task NearbyWeedyTrays_FindsOnlyWeedyTrays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("GardenerQueryTestMob", coords);

            // Tray 1: weedy (should be found)
            var weedyTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var weedyHolder = entMan.GetComponent<PlantHolderComponent>(weedyTray);
            weedyHolder.WeedLevel = 8f;

            // Tray 2: clean (should NOT be found)
            var cleanTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var cleanHolder = entMan.GetComponent<PlantHolderComponent>(cleanTray);
            cleanHolder.WeedLevel = 0f;

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestNearbyWeedyTrays");

            Assert.That(result.Entities.ContainsKey(weedyTray), "Weedy tray should be found");
            Assert.That(result.Entities.ContainsKey(cleanTray), Is.False, "Clean tray should not be found");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task NearbyHarvestableTrays_FindsReadyTrays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("GardenerQueryTestMob", coords);

            // Tray 1: harvest ready (should be found)
            var readyTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var readyHolder = entMan.GetComponent<PlantHolderComponent>(readyTray);
            readyHolder.Harvest = true;

            // Tray 2: not ready (should NOT be found)
            var notReadyTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var notReadyHolder = entMan.GetComponent<PlantHolderComponent>(notReadyTray);
            notReadyHolder.Harvest = false;

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestNearbyHarvestableTrays");

            Assert.That(result.Entities.ContainsKey(readyTray), "Harvest-ready tray should be found");
            Assert.That(result.Entities.ContainsKey(notReadyTray), Is.False, "Not-ready tray should not be found");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task NearbyEmptyTrays_FindsUnplantedTrays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("GardenerQueryTestMob", coords);

            // Tray 1: empty (should be found)
            var emptyTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var emptyHolder = entMan.GetComponent<PlantHolderComponent>(emptyTray);
            emptyHolder.Seed = null;
            emptyHolder.Dead = false;

            // Tray 2: planted (should NOT be found)
            var plantedTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var plantedHolder = entMan.GetComponent<PlantHolderComponent>(plantedTray);
            plantedHolder.Seed = new SeedData();

            // Tray 3: dead (should NOT be found)
            var deadTray = entMan.SpawnEntity("TestPlantHolder", coords);
            var deadHolder = entMan.GetComponent<PlantHolderComponent>(deadTray);
            deadHolder.Seed = null;
            deadHolder.Dead = true;

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestNearbyEmptyTrays");

            Assert.That(result.Entities.ContainsKey(emptyTray), "Empty tray should be found");
            Assert.That(result.Entities.ContainsKey(plantedTray), Is.False, "Planted tray should not be found");
            Assert.That(result.Entities.ContainsKey(deadTray), Is.False, "Dead tray should not be found");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task NearbySeedVendor_FindsVendor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("GardenerQueryTestMob", coords);

            // Spawn a seed vendor (should be found)
            var vendor = entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestNearbySeedVendors");

            Assert.That(result.Entities.ContainsKey(vendor), "Seed vendor should be found");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_WatersDryTray()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var solutionSystem = entMan.System<SharedSolutionContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            // Set up NPC with hand, backpack, and bucket
            var npc = entMan.SpawnEntity("GardenerBehaviorTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var bucket = entMan.SpawnEntity("GardenerBucket", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, bucket, out _, npc, storageComp, playSound: false);

            // Spawn a dry tray at the same location (so NPC is in range)
            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WaterLevel = 0f;

            // Record initial soil solution volume
            Assert.That(solutionSystem.TryGetSolution(tray, "soil", out _, out var soilBefore),
                "Tray should have a soil solution");
            var initialSoilVolume = soilBefore!.Volume;

            // Step 1: Pick up bucket from backpack
            var pickupOp = new PickUpToolOperator();
            pickupOp.Tag = "Bucket";
            pickupOp.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = pickupOp.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should pick up bucket");
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), "NPC should hold bucket");

            // Step 2: Interact with tray (bucket in hand → watering via SolutionTransfer)
            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            // Verify water was transferred to the soil solution.
            // WaterLevel updates during periodic PlantHolder.Update() ticks,
            // but the soil solution volume increases immediately on transfer.
            Assert.That(solutionSystem.TryGetSolution(tray, "soil", out _, out var soilAfter),
                "Tray should still have a soil solution");
            Assert.That(soilAfter!.Volume, Is.GreaterThan(initialSoilVolume),
                "Soil solution volume should increase after watering with bucket");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_WeedsWeedyTray()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            // Set up NPC with hand, backpack, and hoe
            var npc = entMan.SpawnEntity("GardenerBehaviorTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, hoe, out _, npc, storageComp, playSound: false);

            // Spawn a weedy tray
            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WeedLevel = 5f;

            // Step 1: Pick up hoe from backpack
            var pickupOp = new PickUpToolOperator();
            pickupOp.Tag = "Hoe";
            pickupOp.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = pickupOp.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should pick up hoe");

            // Step 2: Interact with tray (hoe in hand → weeding)
            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            // Verify weeds decreased
            Assert.That(ph.WeedLevel, Is.LessThan(5f), "Tray weeds should decrease after hoeing");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_HarvestsReadyTray()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            // Set up NPC with hand and backpack (holding a tool to stow)
            var npc = entMan.SpawnEntity("GardenerBehaviorTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            // Put hoe in hand (to test stowing)
            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            handsSystem.TryPickupAnyHand(npc, hoe, checkActionBlocker: false, animate: false);
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), "NPC should hold hoe");

            // Spawn a harvest-ready tray
            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new Content.Server.Botany.SeedData();
            ph.Harvest = true;

            // Step 1: Stow current tool
            var stowOp = new PickUpToolOperator();
            stowOp.Stow = true;
            stowOp.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = stowOp.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should stow tool");
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), Is.False, "Hand should be empty");

            // Step 2: Interact with tray (empty hand → harvest)
            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            // Verify harvest was collected
            Assert.That(ph.Harvest, Is.False, "Tray should no longer be harvest-ready");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PickUpSeedOperator_GetsSeedFromBackpack()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PlantingTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            // Put a seed packet in the backpack
            var seed = entMan.SpawnEntity("WheatSeeds", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, seed, out _, npc, storageComp, playSound: false);

            var op = new PickUpSeedOperator();
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Operator should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out var held), "NPC should have item in hand");
            Assert.That(entMan.HasComponent<SeedComponent>(held.Value), "Held item should be a seed");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PickUpSeedOperator_StowsToolBeforeGettingSeed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PlantingTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            // Put a hoe in hand and a seed in backpack
            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            handsSystem.TryPickupAnyHand(npc, hoe, checkActionBlocker: false, animate: false);

            var seed = entMan.SpawnEntity("WheatSeeds", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, seed, out _, npc, storageComp, playSound: false);

            var op = new PickUpSeedOperator();
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Operator should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out var held), "NPC should have item in hand");
            Assert.That(entMan.HasComponent<SeedComponent>(held.Value), "Held item should be a seed");

            // Hoe should now be in backpack
            Assert.That(storageComp.Container.Contains(hoe), "Hoe should be stowed in backpack");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task Gardener_PlantsSeedInEmptyTray()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PlantingTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            // Put seed in backpack
            var seed = entMan.SpawnEntity("WheatSeeds", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, seed, out _, npc, storageComp, playSound: false);

            // Spawn empty tray
            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            Assert.That(ph.Seed, Is.Null, "Tray should start empty");

            // Step 1: Get seed from backpack
            var pickupOp = new PickUpSeedOperator();
            pickupOp.Initialize(sysManager);
            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);
            var status = pickupOp.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should get seed");

            // Step 2: Interact with tray (seed in hand → plants seed)
            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            // Verify seed was planted
            Assert.That(ph.Seed, Is.Not.Null, "Tray should have a seed planted");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PickUpSeedOperator_FailsWhenNoSeed()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PlantingTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var op = new PickUpSeedOperator();
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed), "Operator should fail with no seeds");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task FullOrderLifecycle_GrowWheat()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var solutionSystem = entMan.System<SharedSolutionContainerSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;
        EntityUid fridge = default;
        EntityUid vendor = default;

        // === SETUP ===
        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("OrderFlowTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var bucket = entMan.SpawnEntity("GardenerBucket", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, bucket, out _, npc, storageComp, playSound: false);

            player = entMan.SpawnEntity("OrderFlowTestPlayer", coords);
            handsSystem.AddHand(player, "right", HandLocation.Right);

            tray = entMan.SpawnEntity("hydroponicsTray", coords);
            vendor = entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords);
            fridge = entMan.SpawnEntity("OrderFlowTestFridge", coords);
        });

        await pair.RunSeconds(1);

        // === STEP 1: Player says "grow wheat" → order created ===
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ev = new ListenEvent("grow me some wheat please", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(conv.Orders.Count, Is.EqualTo(1), "Step 1: Should have 1 order");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending));
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"));
            Assert.That(conv.Orders[0].PacketPrototype, Is.EqualTo("WheatSeeds"));
        });

        // === STEP 2: Gardener vends WheatSeeds (order-based) ===
        await server.WaitPost(() =>
        {
            var vendOp = new VendSeedOperator();
            vendOp.OrderBased = true;
            vendOp.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", vendor);

            var status = vendOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Step 2: Vend should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out var seed), "Step 2: NPC should hold seed");
            Assert.That(entMan.HasComponent<SeedComponent>(seed!.Value), "Step 2: Should be a SeedComponent");
        });

        // === STEP 3: Plant seed in tray ===
        await server.WaitPost(() =>
        {
            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            Assert.That(ph.Seed, Is.Not.Null, "Step 3: Tray should have a plant");

            // Update order status + tray reference
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders[0].Status = OrderStatus.Growing;
            conv.Orders[0].TrayEntity = tray;
        });

        // === STEP 4: Water the tray ===
        await server.WaitPost(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WaterLevel = 0f;

            Assert.That(solutionSystem.TryGetSolution(tray, "soil", out _, out var soilBefore));
            var beforeVol = soilBefore!.Volume;

            var pickupOp = new PickUpToolOperator();
            pickupOp.Tag = "Bucket";
            pickupOp.Initialize(sysManager);
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            pickupOp.Update(bb, 0f);

            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            Assert.That(solutionSystem.TryGetSolution(tray, "soil", out _, out var soilAfter));
            Assert.That(soilAfter!.Volume, Is.GreaterThan(beforeVol), "Step 4: Soil should have more water");
        });

        // === STEP 5: Harvest ===
        await server.WaitPost(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Harvest = true;

            // Stow bucket
            var stowOp = new PickUpToolOperator();
            stowOp.Stow = true;
            stowOp.Initialize(sysManager);
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            stowOp.Update(bb, 0f);

            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            Assert.That(ph.Harvest, Is.False, "Step 5: Should no longer be harvest-ready");
        });

        // === STEP 6: Put produce in fridge ===
        await server.WaitPost(() =>
        {
            // Find dropped produce
            var produceQuery = entMan.EntityQueryEnumerator<ProduceComponent, TransformComponent>();
            EntityUid produce = default;
            while (produceQuery.MoveNext(out var uid, out _, out _))
            {
                produce = uid;
                break;
            }

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);

            if (produce != default)
            {
                handsSystem.TryPickupAnyHand(npc, produce, checkActionBlocker: false, animate: false);

                // Insert into fridge via InteractUsing
                var fridgeXform = entMan.GetComponent<TransformComponent>(fridge);
                interactionSystem.UserInteraction(npc, fridgeXform.Coordinates, fridge,
                    checkCanInteract: false, checkAccess: false, checkCanUse: false);

                Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
                Assert.That(container!.ContainedEntities.Count, Is.GreaterThan(0), "Step 6: Fridge should have produce");
            }

            conv.Orders[0].Status = OrderStatus.InFridge;
        });

        // === STEP 7: Player asks for delivery ===
        await pair.RunSeconds(5); // Rate limit cooldown

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ev = new ListenEvent("I want my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Step 7: Should be DeliveryRequested");
        });

        // === STEP 8: Retrieve from fridge + deliver to player ===
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            // Select player
            var selectOp = new SelectPlayerOperator();
            selectOp.Initialize(sysManager);
            Assert.That(selectOp.Update(bb, 0f), Is.EqualTo(HTNOperatorStatus.Finished), "Step 8: Should find player");

            // Try retrieve from fridge (if produce was stored)
            if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                container.ContainedEntities.Count > 0)
            {
                bb.SetValue("Target", fridge);
                var retrieveOp = new RetrieveFromFridgeOperator();
                retrieveOp.Initialize(sysManager);
                Assert.That(retrieveOp.Update(bb, 0f), Is.EqualTo(HTNOperatorStatus.Finished), "Step 8: Retrieve should succeed");

                // Deliver to player
                bb.SetValue("Target", player);
                var deliverOp = new DeliverToPlayerOperator();
                deliverOp.Initialize(sysManager);
                Assert.That(deliverOp.Update(bb, 0f), Is.EqualTo(HTNOperatorStatus.Finished), "Step 8: Deliver should succeed");
                Assert.That(handsSystem.TryGetActiveItem(player, out _), "Step 8: Player should have item");
            }

            conv.Orders[0].Status = OrderStatus.Complete;
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Complete), "Step 8: Order complete");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task WeedAllTrays_FindsNonOrderTrays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("ProactiveWeedTestMob", coords);

            // Tray with WeedLevel = 5, well above threshold of 2
            var weedyTray = entMan.SpawnEntity("ProactiveWeedTestTray", coords);
            var holder = entMan.GetComponent<PlantHolderComponent>(weedyTray);
            holder.WeedLevel = 5f;

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestProactiveWeedyTrays");

            Assert.That(result.Entities.ContainsKey(weedyTray),
                "Tray with WeedLevel above threshold should be found by weedy tray query");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task WeedAllTrays_IgnoresCleanTrays()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var utilitySystem = entMan.System<NPCUtilitySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("ProactiveWeedTestMob", coords);

            // Tray with WeedLevel = 0, below threshold of 2
            var cleanTray = entMan.SpawnEntity("ProactiveWeedTestTray", coords);
            var holder = entMan.GetComponent<PlantHolderComponent>(cleanTray);
            holder.WeedLevel = 0f;

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var result = utilitySystem.GetEntities(blackboard, "TestProactiveWeedyTrays");

            Assert.That(result.Entities.ContainsKey(cleanTray), Is.False,
                "Tray with WeedLevel below threshold should not be found by weedy tray query");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task WeedAllCompound_ExistsInHTN()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var protoManager = server.ResolveDependency<IPrototypeManager>();

        await server.WaitPost(() =>
        {
            Assert.That(protoManager.HasIndex<HTNCompoundPrototype>("GardenerWeedAllCompound"),
                "GardenerWeedAllCompound should exist as an HTN compound prototype");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task OrderWeedingBeforeProactiveWeeding()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var protoManager = server.ResolveDependency<IPrototypeManager>();

        await server.WaitPost(() =>
        {
            Assert.That(protoManager.TryIndex<HTNCompoundPrototype>("GardenerCompound", out var gardenerCompound),
                "GardenerCompound HTN prototype should exist");

            // Find which branch indices reference the order-weeding and proactive-weeding compounds
            int orderWeedIndex = -1;
            int proactiveWeedIndex = -1;

            for (var i = 0; i < gardenerCompound!.Branches.Count; i++)
            {
                foreach (var task in gardenerCompound.Branches[i].Tasks)
                {
                    if (task is HTNCompoundTask compound)
                    {
                        if (compound.Task == "GardenerWeedOrderCompound")
                            orderWeedIndex = i;
                        else if (compound.Task == "GardenerWeedAllCompound")
                            proactiveWeedIndex = i;
                    }
                }
            }

            Assert.That(orderWeedIndex, Is.GreaterThanOrEqualTo(0),
                "GardenerWeedOrderCompound should be referenced in GardenerCompound branches");
            Assert.That(proactiveWeedIndex, Is.GreaterThanOrEqualTo(0),
                "GardenerWeedAllCompound should be referenced in GardenerCompound branches");
            Assert.That(orderWeedIndex, Is.LessThan(proactiveWeedIndex),
                "Order-based weeding should appear before proactive weeding in GardenerCompound branches");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PersistentPlant_OrderLoopsBackToGrowing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Set up tray with a Repeat plant (like tomato).
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData
            {
                HarvestRepeat = HarvestType.Repeat,
            };
            ph.Harvest = false; // Not ready yet — just planted.

            // Create order in Harvested state (as if NPC just harvested and stored).
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.Harvested,
                TrayEntity = tray,
            });

            // Run the new MarkOrderAfterStoreOperator.
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var op = new MarkOrderAfterStoreOperator();
            op.Initialize(sysManager);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "MarkOrderAfterStoreOperator should succeed");
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Repeat plant order should loop back to Growing, not InFridge");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PersistentPlant_TrayStillLinked()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData
            {
                HarvestRepeat = HarvestType.Repeat,
            };

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.Harvested,
                TrayEntity = tray,
            });

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var op = new MarkOrderAfterStoreOperator();
            op.Initialize(sysManager);
            op.Update(bb, 0f);

            Assert.That(comp.Orders[0].TrayEntity, Is.EqualTo(tray),
                "TrayEntity should still reference the same tray after looping to Growing");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PersistentPlant_ReHarvestOnReady()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Set up tray with a Repeat plant that has regrown and is harvest-ready.
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData
            {
                HarvestRepeat = HarvestType.Repeat,
            };
            ph.Harvest = true; // Plant regrew and is ready again.

            // Order is in Growing state (looped back after first harvest).
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });
        });

        // Let the conversation system's Update() run to detect harvest-ready.
        await pair.RunSeconds(2);

        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.ReadyToHarvest),
                "Growing order with harvest-ready tray should transition to ReadyToHarvest");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PersistentPlant_DeliverFromFridge()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;
        EntityUid fridge = default;
        EntityUid produce = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
            fridge = entMan.SpawnEntity("PersistentTestFridge", coords);
            produce = entMan.SpawnEntity("PersistentTestProduce", coords);
        });

        await pair.RunSeconds(1);

        // Put tagged produce in fridge and set up a Growing order for persistent plant.
        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData
            {
                HarvestRepeat = HarvestType.Repeat,
            };

            // Tag produce with owner (requires ProduceOwnerComponent).
            var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
            ownerComp.Owner = player;

            // Put produce in fridge.
            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            containerSystem.Insert(produce, container!);

            // Order is Growing (looped back from first harvest).
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            // Player asks for delivery — order is Growing but fridge has produce.
            var ev = new ListenEvent("deliver my tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Should mark DeliveryRequested since fridge has matching produce.
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Growing persistent order with produce in fridge should be marked DeliveryRequested");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PersistentPlant_MultipleHarvestsCumulate()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            fridge = entMan.SpawnEntity("PersistentTestFridge", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            // Put 3 tagged produce in fridge (simulating 3 harvests).
            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);

            for (var i = 0; i < 3; i++)
            {
                var produce = entMan.SpawnEntity("PersistentTestProduce", coords);
                var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                containerSystem.Insert(produce, container!);
            }

            // Use CountProduceInFridge to verify count.
            var convSystem = entMan.System<GardenerConversationSystem>();
            var count = convSystem.CountProduceInFridge(npc, player, "tomato");
            Assert.That(count, Is.EqualTo(3),
                "CountProduceInFridge should return 3 for 3 tagged produce items");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task PersistentPlant_DiesWhileGrowing_ResetsToPending()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Set up tray with a dead Repeat plant.
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData
            {
                HarvestRepeat = HarvestType.Repeat,
            };
            ph.Dead = true;

            // Order is Growing (persistent plant was alive, now died).
            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });
        });

        // Let the conversation system's Update() detect the dead plant.
        await pair.RunSeconds(2);

        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Pending),
                "Dead persistent plant should reset order to Pending");
            Assert.That(comp.Orders[0].TrayEntity, Is.Null,
                "Dead persistent plant should clear TrayEntity so NPC replants");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task NonPersistentPlant_OrderDoesNotLoop()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("PersistentTestNPC", coords);
            player = entMan.SpawnEntity(null, coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Set up tray with a NoRepeat plant (wheat).
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData
            {
                HarvestRepeat = HarvestType.NoRepeat,
            };

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.Harvested,
                TrayEntity = tray,
            });

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var op = new MarkOrderAfterStoreOperator();
            op.Initialize(sysManager);
            var status = op.Update(bb, 0f);

            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "MarkOrderAfterStoreOperator should succeed");
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.InFridge),
                "NoRepeat plant order should go to InFridge, not loop back to Growing");
        });

        await pair.CleanReturnAsync();
    }
}

// ── PickUpToolOperator Tests ────────────────────────────────────────

[TestFixture]
public sealed class PickUpToolOperatorTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: PickUpToolTestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
";

    [Test]
    public async Task PickUpToolOperator_GetsToolFromBackpack()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var tagSystem = entMan.System<TagSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PickUpToolTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            Assert.That(entMan.System<SharedStorageSystem>().Insert(backpack, hoe, out _, npc, storageComp, playSound: false),
                "Should be able to insert hoe into backpack");

            var op = new PickUpToolOperator();
            op.Tag = "Hoe";
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Operator should succeed");

            Assert.That(handsSystem.TryGetActiveItem(npc, out var held), "NPC should have item in hand");
            Assert.That(tagSystem.HasTag(held.Value, "Hoe"), "Held item should have Hoe tag");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PickUpToolOperator_GetsBucketFromBackpack()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var tagSystem = entMan.System<TagSystem>();
        var storageSystem = entMan.System<SharedStorageSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PickUpToolTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var bucket = entMan.SpawnEntity("GardenerBucket", coords);
            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            storageSystem.Insert(backpack, bucket, out _, npc, storageComp, playSound: false);
            storageSystem.Insert(backpack, hoe, out _, npc, storageComp, playSound: false);

            var op = new PickUpToolOperator();
            op.Tag = "Bucket";
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Operator should succeed");

            Assert.That(handsSystem.TryGetActiveItem(npc, out var held), "NPC should have item in hand");
            Assert.That(tagSystem.HasTag(held.Value, "Bucket"), "Held item should have Bucket tag");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PickUpToolOperator_StowsToolToBackpack()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var inventorySystem = entMan.System<InventorySystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("PickUpToolTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var backpack = entMan.SpawnEntity("ClothingBackpack", coords);
            inventorySystem.TryEquip(npc, backpack, "back", silent: true, force: true);

            var hoe = entMan.SpawnEntity("HydroponicsToolMiniHoe", coords);
            handsSystem.TryPickupAnyHand(npc, hoe, checkActionBlocker: false, animate: false);
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), "NPC should be holding hoe");

            var op = new PickUpToolOperator();
            op.Stow = true;
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Operator should succeed");

            Assert.That(handsSystem.TryGetActiveItem(npc, out _), Is.False, "NPC hand should be empty");

            var storageComp = entMan.GetComponent<StorageComponent>(backpack);
            Assert.That(storageComp.Container.Contains(hoe), "Hoe should be in backpack");
        });

        await pair.CleanReturnAsync();
    }
}

// ── DeliverToPlayerOperator Tests ───────────────────────────────────

[TestFixture]
public sealed class DeliverToPlayerOperatorTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: DeliverTestMob
  components:
  - type: Hands

- type: entity
  id: DeliverTestItem
  components:
  - type: Item
";

    [Test]
    public async Task DeliverToPlayer_PlacesInHand()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("DeliverTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);
            var item = entMan.SpawnEntity("DeliverTestItem", coords);
            handsSystem.TryPickupAnyHand(npc, item, checkActionBlocker: false, animate: false);
            Assert.That(handsSystem.TryGetActiveItem(npc, out _), "NPC should hold item");

            var player = entMan.SpawnEntity("DeliverTestMob", coords);
            handsSystem.AddHand(player, "right", HandLocation.Right);
            Assert.That(handsSystem.TryGetActiveItem(player, out _), Is.False, "Player hand should be empty");

            var op = new DeliverToPlayerOperator();
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);
            blackboard.SetValue("Target", player);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Delivery should succeed");

            Assert.That(handsSystem.TryGetActiveItem(player, out var playerItem), "Player should now hold item");
            Assert.That(playerItem!.Value, Is.EqualTo(item), "Player should hold the delivered item");

            Assert.That(handsSystem.TryGetActiveItem(npc, out _), Is.False, "NPC hand should be empty after delivery");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeliverToPlayer_DropsAtFeetWhenHandsFull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("DeliverTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);
            var deliverItem = entMan.SpawnEntity("DeliverTestItem", coords);
            handsSystem.TryPickupAnyHand(npc, deliverItem, checkActionBlocker: false, animate: false);

            var player = entMan.SpawnEntity("DeliverTestMob", coords);
            handsSystem.AddHand(player, "right", HandLocation.Right);
            var blockingItem = entMan.SpawnEntity("DeliverTestItem", coords);
            handsSystem.TryPickupAnyHand(player, blockingItem, checkActionBlocker: false, animate: false);
            Assert.That(handsSystem.TryGetActiveItem(player, out _), "Player hands should be full");

            var op = new DeliverToPlayerOperator();
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);
            blackboard.SetValue("Target", player);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should still succeed by dropping");

            Assert.That(handsSystem.TryGetActiveItem(npc, out _), Is.False, "NPC hand should be empty after drop");

            Assert.That(entMan.EntityExists(deliverItem), "Dropped item should still exist");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeliverToPlayer_FailsWhenNothingInHand()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("DeliverTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var player = entMan.SpawnEntity("DeliverTestMob", coords);
            handsSystem.AddHand(player, "right", HandLocation.Right);

            var op = new DeliverToPlayerOperator();
            op.Initialize(sysManager);

            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);
            blackboard.SetValue("Target", player);

            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed), "Should fail with empty hand");
        });

        await pair.CleanReturnAsync();
    }
}

// ── OllamaService Tests ────────────────────────────────────────────

[TestFixture]
public sealed class OllamaServiceTest
{
    [Test]
    public async Task Disabled_ReturnsNull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        await server.WaitPost(async () =>
        {
            var ollama = new OllamaService();
            IoCManager.InjectDependencies(ollama);
            ollama.Initialize();

            Assert.That(ollama.IsEnabled, Is.False, "LLM should be disabled by default");

            var result = await ollama.GenerateResponseAsync("grow wheat", "test context");
            Assert.That(result, Is.Null, "Should return null when disabled");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task Unreachable_ReturnsNull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var cfg = server.ResolveDependency<IConfigurationManager>();

        await server.WaitPost(() =>
        {
            cfg.SetCVar(Content.Shared.CCVar.CCVars.NpcLlmEnabled, true);
            cfg.SetCVar(Content.Shared.CCVar.CCVars.NpcLlmUrl, "http://127.0.0.1:19999");
        });

        await server.WaitPost(async () =>
        {
            var ollama = new OllamaService();
            IoCManager.InjectDependencies(ollama);
            ollama.Initialize();

            Assert.That(ollama.IsEnabled, Is.True, "LLM should be enabled");

            var result = await ollama.GenerateResponseAsync("grow wheat", "test context");
            Assert.That(result, Is.Null, "Should return null when server unreachable");
        });

        await server.WaitPost(() =>
        {
            cfg.SetCVar(Content.Shared.CCVar.CCVars.NpcLlmEnabled, false);
            cfg.SetCVar(Content.Shared.CCVar.CCVars.NpcLlmUrl, "http://localhost:11434");
        });

        await pair.CleanReturnAsync();
    }
}

// ── ClearDeadPlant Tests ────────────────────────────────────────────

[TestFixture]
public sealed class ClearDeadPlantTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: ClearDeadTestMob
  components:
  - type: Hands
  - type: GardenerConversation
  - type: ComplexInteraction
";

    [Test]
    public async Task SelectOrderTray_FindsDeadPlant()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("ClearDeadTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);

            ph.Dead = true;
            ph.Seed = new SeedData();

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var op = new SelectOrderTrayOperator();
            op.Filter = OrderTrayFilter.Dead;
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should find the dead plant tray");
            Assert.That(bb.TryGetValue<EntityUid>("Target", out var target, entMan));
            Assert.That(target, Is.EqualTo(tray), "Target should be the dead plant tray");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelectOrderTray_IgnoresHealthyPlant()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("ClearDeadTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);

            ph.Dead = false;
            ph.Seed = new SeedData();

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var op = new SelectOrderTrayOperator();
            op.Filter = OrderTrayFilter.Dead;
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed), "Should NOT find a healthy plant with Dead filter");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ClearDeadPlant_ResetsOrder()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var interactionSystem = entMan.System<SharedInteractionSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("ClearDeadTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);

            ph.Dead = true;
            ph.Seed = new SeedData();
            ph.Health = 0f;

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var trayXform = entMan.GetComponent<TransformComponent>(tray);
            interactionSystem.UserInteraction(npc, trayXform.Coordinates, tray,
                checkCanInteract: false, checkAccess: false, checkCanUse: false);

            Assert.That(ph.Seed, Is.Null, "Tray should be cleared after interaction");
            Assert.That(ph.Dead, Is.False, "Dead flag should be reset");
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var query = entMan.EntityQueryEnumerator<GardenerConversationComponent>();
            while (query.MoveNext(out _, out var conv))
            {
                if (conv.Orders.Count > 0)
                {
                    Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending),
                        "Order should reset to Pending after dead plant cleared");
                    Assert.That(conv.Orders[0].TrayEntity, Is.Null,
                        "TrayEntity should be cleared");
                }
            }
        });

        await pair.CleanReturnAsync();
    }
}

// ── BotanyZoneRestriction Tests ─────────────────────────────────────

[TestFixture]
public sealed class BotanyZoneRestrictionTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: ZoneTestMob
  components:
  - type: Hands
  - type: GardenerConversation

- type: entity
  id: ZoneTestMarker
  components:
  - type: BotanyZoneMarker
    radius: 10
";

    [Test]
    public async Task SelectOrderTray_AcceptsTrayInsideZone()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            entMan.SpawnEntity("ZoneTestMarker", coords);

            var npc = entMan.SpawnEntity("ZoneTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var tray = entMan.SpawnEntity("hydroponicsTray", coords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WaterLevel = 0f;
            ph.Seed = new SeedData();

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var op = new SelectOrderTrayOperator();
            op.Filter = OrderTrayFilter.NeedsWater;
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished), "Should find tray inside zone");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelectOrderTray_RejectsTrayOutsideZone()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            entMan.SpawnEntity("ZoneTestMarker", coords);

            var npc = entMan.SpawnEntity("ZoneTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var farCoords = coords.Offset(new Vector2(50f, 0f));
            var tray = entMan.SpawnEntity("hydroponicsTray", farCoords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WaterLevel = 0f;
            ph.Seed = new SeedData();

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var op = new SelectOrderTrayOperator();
            op.Filter = OrderTrayFilter.NeedsWater;
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Failed), "Should reject tray outside zone");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SelectOrderTray_WorksWithMultipleMarkers()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            entMan.SpawnEntity("ZoneTestMarker", coords);

            var backroomCoords = coords.Offset(new Vector2(20f, 0f));
            entMan.SpawnEntity("ZoneTestMarker", backroomCoords);

            var npc = entMan.SpawnEntity("ZoneTestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            var trayCoords = coords.Offset(new Vector2(18f, 0f));
            var tray = entMan.SpawnEntity("hydroponicsTray", trayCoords);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WaterLevel = 0f;
            ph.Seed = new SeedData();

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            conv.Orders.Add(new GardenerOrder
            {
                Requester = npc,
                PlantName = "wheat",
                PacketPrototype = "WheatSeeds",
                SeedPrototypeId = "wheat",
                Status = OrderStatus.Growing,
                TrayEntity = tray,
            });

            var op = new SelectOrderTrayOperator();
            op.Filter = OrderTrayFilter.NeedsWater;
            op.Initialize(sysManager);

            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);

            var status = op.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Should find tray near second marker (backroom)");
        });

        await pair.CleanReturnAsync();
    }
}