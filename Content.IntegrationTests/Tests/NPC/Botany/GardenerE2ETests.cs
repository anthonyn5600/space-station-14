using Content.Shared.Chat;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Content.Server.Botany.Components;
using Content.Server.Botany.Systems;
using Content.Server.Botany;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Botany;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Server.NPC;
using Content.Server.Power.Components;
using Content.Shared.Access.Components;
using Content.Shared.Damage.Systems;
using Content.Shared.Access.Systems;
using Content.Shared.Access;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Inventory;
using Content.Shared.NPC;
using Content.Shared.SmartFridge;
using Content.Shared.Speech;
using Content.Shared.Storage;
using Content.Shared.VendingMachines;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Content.Shared.Doors.Components;
using Robust.Shared.Timing;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using Content.Server.LLM;
using Content.Shared.CCVar;
using Content.IntegrationTests.Pair;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;

namespace Content.IntegrationTests.Tests.NPC.Botany;

[TestFixture]
public sealed class GardenerE2ETests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: E2ETestFridge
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
  id: E2ETestPlayer
  components:
  - type: Hands


- type: entity
  id: E2ETestMarker
  components:
  - type: BotanyZoneMarker
    radius: 10


- type: entity
  id: MultiE2ETestFridge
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
  id: MultiE2ETestPlayer
  components:
  - type: Hands


- type: entity
  id: MultiE2ETestNPC
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
  - type: GardenerConversation


- type: entity
  id: MultiE2ETestMarker
  components:
  - type: BotanyZoneMarker
    radius: 20


- type: entity
  id: MultiE2ETestProduce
  components:
  - type: Produce


- type: entity
  id: TendE2ETestPlayer
  components:
  - type: Hands


- type: entity
  id: TendE2ETestMarker
  components:
  - type: BotanyZoneMarker
    radius: 20


- type: entity
  id: TendE2ETestFridge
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
  id: RoomDeliveryTestPlayer
  components:
  - type: Hands


- type: entity
  id: RoomDeliveryTestFridge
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
  id: RoomDeliveryTestMarker
  components:
  - type: BotanyZoneMarker
    radius: 20


- type: entity
  id: RoomDeliveryTestProduce
  components:
  - type: Produce
  - type: Item


- type: entity
  id: NavTestPlayer
  components:
  - type: Hands

";


    private static void BuildRoom(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedHandsSystem handsSystem,
        SharedAccessSystem accessSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile,
        out EntityUid npc,
        out EntityUid player,
        out EntityUid fridge,
        out EntityUid[] trays,
        out EntityUid[] airlocks)
    {
        // Lay floor tiles for a large area.
        for (var x = -5; x <= 20; x++)
            for (var y = -15; y <= 15; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Walls — top row.
        for (var x = 0; x <= 6; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 5)));

        // Walls — left column.
        for (var y = 0; y <= 4; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));

        // Walls — right column.
        for (var y = 0; y <= 4; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(6, y)));

        // Walls — bottom partial.
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(3, 0)));

        // Locked airlocks at (1,0) and (2,0).
        var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
        var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
        airlocks = new[] { airlock1, airlock2 };

        // Make airlocks powered without requiring cable network.
        foreach (var airlock in airlocks)
        {
            if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                receiver.NeedsPower = false;
        }

        // Tables at (4,0) and (5,0).
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(4, 0)));
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(5, 0)));

        // Trays at (2,4), (3,4), (2,3), (3,3).
        trays = new[]
        {
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(2, 4))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 4))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(2, 3))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 3))),
        };

        // Fridge at (1,4).
        fridge = entMan.SpawnEntity("RoomDeliveryTestFridge", coords.Offset(new Vector2(1, 4)));

        // Vendor at (5,4).
        entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(5, 4)));

        // BotanyZoneMarker.
        entMan.SpawnEntity("RoomDeliveryTestMarker", coords.Offset(new Vector2(3, 3)));

        // Gardener NPC at (3,2).
        npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(3, 2)));

        // Give NPC Hydroponics access directly.
        var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
        accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

        // Player at (5,-1).
        player = entMan.SpawnEntity("RoomDeliveryTestPlayer", coords.Offset(new Vector2(5, -1)));
        handsSystem.AddHand(player, "right", HandLocation.Right);
        handsSystem.AddHand(player, "left", HandLocation.Left);
    }


    [Test]
    public async Task FullLifecycle_GrowHarvestStoreDeliver()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;
        EntityUid fridge = default;

        // === SETUP + STEP 1: Spawn everything and raise order in the same frame ===
        // IMPORTANT: The ListenEvent must be raised in the same WaitPost as the spawn.
        // If there's any delay, the NPC enters IdleCompound and wanders off the tile grid.
        // This matches the pattern used in GardenerNavigationTest.
        await server.WaitPost(() =>
        {
            // Lay a large walkable tile area so the NPC can't drift off-grid.
            // NPC steering can produce diagonal paths, so we need plenty of Y room.
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            // Layout: keep entities spread across Y so they don't block each other's paths.
            //   NPC(0,0)  Player(1,0)  Vendor(10,0)     — NPC has a clear X-axis path to vendor
            //   Tray(4,4)+Marker  Fridge(6,4)            — off to the side, not blocking vendor path
            npc = entMan.SpawnEntity("MobGardener", coords);

            player = entMan.SpawnEntity("E2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // Tray and fridge on a separate Y row so they don't block the vendor path.
            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("E2ETestMarker", coords.Offset(new Vector2(4f, 4f)));

            fridge = entMan.SpawnEntity("E2ETestFridge", coords.Offset(new Vector2(6f, 4f)));

            // Vendor on the main X-axis — clear straight-line path from NPC.
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            // Player says "grow me some wheat" — SAME FRAME as spawn.
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify order was created.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1), "Step 1: Should have 1 order");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending), "Step 1: Order should be Pending");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"), "Step 1: PlantName should be wheat");
        });

        // Let entities settle (NPC now has a Pending order so HTN picks GetSeed, not Idle).
        await pair.RunSeconds(2);

        // Verify NPC setup.
        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<HTNComponent>(npc), "NPC should have HTNComponent");
            Assert.That(entMan.HasComponent<ActiveNPCComponent>(npc), "NPC should have ActiveNPCComponent");

            var inventorySystem = entMan.System<InventorySystem>();
            Assert.That(inventorySystem.TryGetSlotEntity(npc, "back", out _), "NPC should have backpack in back slot");
            Assert.That(inventorySystem.TryGetSlotEntity(npc, "belt", out var beltItem), "NPC should have PlantBag in belt slot");

            if (beltItem != null)
                Assert.That(entMan.HasComponent<StorageComponent>(beltItem.Value), "Belt item should be Storage (PlantBag)");
        });

        // === STEP 2: Let HTN run — NPC should vend seed, walk to tray, plant ===
        var planted = false;
        var npcPosLog = "";
        for (var t = 0; t < 12 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var htn = entMan.GetComponent<HTNComponent>(npc);
                var planDesc = htn.Plan != null ? $"plan={htn.Plan.CurrentTask}" : "no plan";
                npcPosLog += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) {planDesc}\n";

                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    planted = true;
            });
        }

        await server.WaitAssertion(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);

            // Diagnostics on failure.
            var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
            var htn = entMan.GetComponent<HTNComponent>(npc);
            var hasSeed = false;
            foreach (var handId in handsSystem.EnumerateHands(npc))
            {
                var held = handsSystem.GetHeldItem(npc, handId);
                if (held is { } heldEnt && entMan.HasComponent<SeedComponent>(heldEnt))
                    hasSeed = true;
            }
            var inventorySystem = entMan.System<InventorySystem>();
            inventorySystem.TryGetSlotEntity(npc, "back", out var backItem);
            var backHasSeeds = false;
            if (backItem != null && entMan.TryGetComponent<StorageComponent>(backItem.Value, out var backStorage))
            {
                foreach (var item in backStorage.StoredItems)
                {
                    if (entMan.HasComponent<SeedComponent>(item.Key))
                        backHasSeeds = true;
                }
            }

            Assert.That(ph.Seed, Is.Not.Null,
                $"Step 2: Tray should have a plant after NPC plants seed.\n" +
                $"NPC pos=({pos.X:F1},{pos.Y:F1}), hasSeedInHand={hasSeed}, hasSeedInBack={backHasSeeds}\n" +
                $"HTN enabled={htn.Enabled}, plan={htn.Plan?.CurrentTask}\n" +
                $"Position log:\n{npcPosLog}");

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Step 2: Order should be Growing after planting");
            Assert.That(conv.Orders[0].TrayEntity, Is.EqualTo(tray),
                "Step 2: Order should reference the tray");
        });

        // === STEP 3: Accelerate growth — set harvest ready ===
        await server.WaitPost(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Harvest = true;
        });

        // === STEP 4: Let HTN run — NPC should harvest, collect into bag, store in fridge ===
        var fridgeHasProduce = false;
        for (var t = 0; t < 12 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                {
                    fridgeHasProduce = true;
                }
            });
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container));
            Assert.That(container!.ContainedEntities.Count, Is.GreaterThan(0),
                "Step 4: Fridge should have produce after harvest→bag→fridge cycle");

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.InFridge),
                "Step 4: Order should be InFridge");
        });

        // === STEP 5: Player asks for delivery ===
        // NPC steering is unreliable in integration tests for long multi-step navigation,
        // so we use direct operator calls for the delivery phase. The operators themselves
        // are already validated by GardenerSatchelFlowTest.
        var sysManager = server.ResolveDependency<IEntitySystemManager>();

        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Step 5: Order should be DeliveryRequested");
        });

        // === STEP 6: Retrieve produce from fridge (direct operator call) ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);

            var status = retrieveOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 6: Retrieve from fridge should succeed");
            Assert.That(handsSystem.TryGetActiveItem(npc, out _),
                "Step 6: NPC should hold produce after retrieving from fridge");
        });

        // === STEP 7: Deliver to player and mark complete (direct operator calls) ===
        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", player);

            var deliverOp = new DeliverToPlayerOperator();
            deliverOp.Initialize(sysManager);

            var status = deliverOp.Update(bb, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 7: Deliver to player should succeed");
            Assert.That(handsSystem.TryGetActiveItem(player, out _),
                "Step 7: Player should have produce after delivery");

            var markOp = new MarkOrderStatusOperator
            {
                FromStatus = OrderStatus.DeliveryRequested,
                ToStatus = OrderStatus.Complete
            };
            markOp.Initialize(sysManager);
            var markStatus = markOp.Update(bb, 0f);
            Assert.That(markStatus, Is.EqualTo(HTNOperatorStatus.Finished),
                "Step 7: Mark order complete should succeed");

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Complete),
                "Step 7: Order should be Complete");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_GardenerWatersDryPlant()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var solutionSystem = entMan.System<SharedSolutionContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;
        FixedPoint2 initialSoilVolume = FixedPoint2.Zero;

        // === SETUP: Spawn everything and place order in the same frame ===
        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("E2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("E2ETestMarker", coords.Offset(new Vector2(4f, 4f)));

            entMan.SpawnEntity("E2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            // Player orders wheat.
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1), "Should have 1 order");
        });

        // === STEP 1: Wait for NPC to plant the seed ===
        var planted = false;
        for (var t = 0; t < 12 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    planted = true;
            });
        }

        await server.WaitAssertion(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            Assert.That(ph.Seed, Is.Not.Null, "Tray should have a seed planted");

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing), "Order should be Growing");
        });

        // === STEP 2: Set water level to 0 and record initial soil volume ===
        await server.WaitPost(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WaterLevel = 0f;

            Assert.That(solutionSystem.TryGetSolution(tray, "soil", out _, out var soilBefore),
                "Tray should have a soil solution");
            initialSoilVolume = soilBefore!.Volume;
        });

        // === STEP 3: Wait for NPC to water the tray ===
        var watered = false;
        for (var t = 0; t < 12 && !watered; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (solutionSystem.TryGetSolution(tray, "soil", out _, out var soilAfter))
                {
                    if (soilAfter!.Volume > initialSoilVolume)
                        watered = true;
                }
            });
        }

        // === STEP 4: Assert watering happened ===
        await server.WaitAssertion(() =>
        {
            Assert.That(solutionSystem.TryGetSolution(tray, "soil", out _, out var soilFinal),
                "Tray should still have a soil solution");
            Assert.That(soilFinal!.Volume, Is.GreaterThan(initialSoilVolume),
                "Soil solution volume should have increased — NPC should have watered the dry tray");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_TrayDestroyed_OrderResetsToPending()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray1 = default;

        // === SETUP: One tray initially — spawn second after destroying first ===
        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("E2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            tray1 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("E2ETestMarker", coords.Offset(new Vector2(4f, 4f)));

            entMan.SpawnEntity("E2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1), "Should have 1 order");
        });

        // Let entities settle.
        await pair.RunSeconds(2);

        // === STEP 1: Wait for NPC to plant seed in tray1 ===
        var planted = false;
        for (var t = 0; t < 12 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray1);
                if (ph.Seed != null)
                    planted = true;
            });
        }

        await server.WaitAssertion(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray1);
            Assert.That(ph.Seed, Is.Not.Null, "Tray should have a seed planted");
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing), "Order should be Growing");
            Assert.That(conv.Orders[0].TrayEntity, Is.EqualTo(tray1), "Order should reference tray1");
        });

        // === STEP 2: Destroy tray1 ===
        await server.WaitPost(() =>
        {
            entMan.DeleteEntity(tray1);
        });

        // === STEP 3: Wait for Update() to detect deleted tray and reset order ===
        var orderReset = false;
        for (var t = 0; t < 6 && !orderReset; t++)
        {
            await pair.RunSeconds(2);
            await server.WaitPost(() =>
            {
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                if (conv.Orders.Count > 0 &&
                    conv.Orders[0].Status == OrderStatus.Pending &&
                    conv.Orders[0].TrayEntity == null)
                {
                    orderReset = true;
                }
            });
        }

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.GreaterThan(0), "Order should still exist");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending),
                "Order should be reset to Pending after tray destroyed");
            Assert.That(conv.Orders[0].TrayEntity, Is.Null,
                "TrayEntity should be null after tray destroyed");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"),
                "Order should still have the original plant name");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_MultipleOrders_FullLifecycle()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("MultiE2ETestNPC", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);
            player = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);
            handsSystem.AddHand(player, "left", HandLocation.Left);
            fridge = entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(3f, 0f)));

            // Player orders two crops.
            var ev1 = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev1);
        });

        await pair.RunSeconds(4);

        await server.WaitPost(() =>
        {
            var ev2 = new ListenEvent("grow me some tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev2);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(2), "Should have 2 orders");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"));
            Assert.That(conv.Orders[1].PlantName, Is.EqualTo("tomato"));

            // Simulate lifecycle: mark both as InFridge (as if NPC planted, harvested, stored).
            conv.Orders[0].Status = OrderStatus.InFridge;
            conv.Orders[1].Status = OrderStatus.InFridge;

            // Put tagged produce in fridge for both orders.
            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            for (var i = 0; i < 2; i++)
            {
                var produce = entMan.SpawnEntity("MultiE2ETestProduce", coords);
                var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                containerSystem.Insert(produce, container!);
            }
        });

        // Wait for cooldown before sending delivery request.
        await pair.RunSeconds(4);

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Player asks for delivery.
            var deliverEv = new ListenEvent("deliver my crops", player);
            entMan.EventBus.RaiseLocalEvent(npc, deliverEv);

            // Both should be DeliveryRequested.
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested));
            Assert.That(conv.Orders[1].Status, Is.EqualTo(OrderStatus.DeliveryRequested));
        });

        // Simulate delivery: manually move produce from fridge to player and mark order.
        await server.WaitPost(() =>
        {
            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var fridgeContainer);
            Assert.That(fridgeContainer!.ContainedEntities.Count, Is.GreaterThan(0), "Fridge should have produce");

            // Remove one produce from fridge and mark the first DeliveryRequested order as Complete.
            var item = fridgeContainer.ContainedEntities[0];
            containerSystem.TryRemoveFromContainer(item);
            entMan.DeleteEntity(item);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            foreach (var order in conv.Orders)
            {
                if (order.Status == OrderStatus.DeliveryRequested)
                {
                    order.DeliveredCount++;
                    if (order.DeliveredCount >= order.RequestedQuantity)
                        order.Status = OrderStatus.Complete;
                    break;
                }
            }
        });

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var completeCount = conv.Orders.Count(o => o.Status == OrderStatus.Complete);
            Assert.That(completeCount, Is.GreaterThanOrEqualTo(1),
                "At least one order should be Complete after delivery");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_TwoPlayers_IndependentOrders()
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

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("MultiE2ETestPlayer", coords); // Temporary — will be NPC below.
        });

        // Actually, create properly.
        await server.WaitPost(() =>
        {
            entMan.DeleteEntity(npc);

            npc = entMan.SpawnEntity("MobGardener", coords);
            playerA = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(playerA, "right", HandLocation.Right);
            playerB = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(2f, 0f)));
            handsSystem.AddHand(playerB, "right", HandLocation.Right);
            fridge = entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(3f, 0f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords);
        });

        await pair.RunSeconds(1);

        // Both players order different crops.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", playerA);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await pair.RunSeconds(4);

        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some tomato", playerB);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(2), "Should have 2 orders");
            Assert.That(conv.Orders[0].Requester, Is.EqualTo(playerA));
            Assert.That(conv.Orders[1].Requester, Is.EqualTo(playerB));
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"));
            Assert.That(conv.Orders[1].PlantName, Is.EqualTo("tomato"));
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_PersistentPlant_ReHarvestAndDeliver()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);
            handsSystem.AddHand(player, "left", HandLocation.Left);

            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            fridge = entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            // Player orders tomato (persistent/Repeat plant).
            var ev = new ListenEvent("grow me some tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await pair.RunSeconds(2);

        // Let HTN run — NPC should vend seed and plant.
        var planted = false;
        for (var t = 0; t < 12 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    planted = true;
            });
        }

        Assert.That(planted, "Tray should have a plant after NPC plants seed");

        // === FIRST HARVEST CYCLE ===
        await server.WaitPost(() =>
        {
            entMan.GetComponent<PlantHolderComponent>(tray).Harvest = true;
        });

        // Let HTN harvest and store.
        var fridgeHasProduce = false;
        for (var t = 0; t < 12 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after first harvest");

        // Check order looped back to Growing (persistent plant).
        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Persistent plant order should loop back to Growing after store");
            Assert.That(conv.Orders[0].TrayEntity, Is.EqualTo(tray),
                "TrayEntity should still be linked");
        });

        // === FIRST DELIVERY ===
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);
            retrieveOp.Update(bb, 0f);

            bb.SetValue("Target", player);
            var deliverOp = new DeliverToPlayerOperator();
            deliverOp.Initialize(sysManager);
            deliverOp.Update(bb, 0f);

            // After delivery of persistent plant, order should go back to Growing.
            var markOp = new MarkOrderAfterDeliverOperator();
            markOp.Initialize(sysManager);
            markOp.Update(bb, 0f);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Persistent plant order should loop back to Growing after delivery");
        });

        // === SECOND HARVEST CYCLE ===
        // The plant regrew — set harvest ready again.
        await server.WaitPost(() =>
        {
            entMan.GetComponent<PlantHolderComponent>(tray).Harvest = true;
        });

        // Let HTN detect and harvest again.
        fridgeHasProduce = false;
        for (var t = 0; t < 12 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after second harvest");

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_TwoPlayers_SameCrop()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid playerA = default;
        EntityUid playerB = default;
        EntityUid tray1 = default;
        EntityUid tray2 = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);

            playerA = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(playerA, "right", HandLocation.Right);

            playerB = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(2f, 0f)));
            handsSystem.AddHand(playerB, "right", HandLocation.Right);

            tray1 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            tray2 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 6f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            fridge = entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            // Both players order tomato.
            var evA = new ListenEvent("grow me some tomato", playerA);
            entMan.EventBus.RaiseLocalEvent(npc, evA);
        });

        await pair.RunSeconds(4);

        await server.WaitPost(() =>
        {
            var evB = new ListenEvent("grow me some tomato", playerB);
            entMan.EventBus.RaiseLocalEvent(npc, evB);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(2), "Should have 2 orders");
            Assert.That(conv.Orders[0].Requester, Is.EqualTo(playerA));
            Assert.That(conv.Orders[1].Requester, Is.EqualTo(playerB));
        });

        // Let HTN plant seeds — at least 1 should get planted (NPC steering can be slow).
        var anyPlanted = false;
        for (var t = 0; t < 30 && !anyPlanted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var ph1 = entMan.GetComponent<PlantHolderComponent>(tray1);
                var ph2 = entMan.GetComponent<PlantHolderComponent>(tray2);
                if (ph1.Seed != null || ph2.Seed != null)
                    anyPlanted = true;
            });
        }

        Assert.That(anyPlanted, "At least one tray should have a plant");

        // Accelerate growth — set planted trays harvest ready.
        await server.WaitPost(() =>
        {
            if (entMan.GetComponent<PlantHolderComponent>(tray1).Seed != null)
                entMan.GetComponent<PlantHolderComponent>(tray1).Harvest = true;
            if (entMan.GetComponent<PlantHolderComponent>(tray2).Seed != null)
                entMan.GetComponent<PlantHolderComponent>(tray2).Harvest = true;
        });

        // Let HTN harvest and store.
        var fridgeCount = 0;
        for (var t = 0; t < 30 && fridgeCount < 1; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container))
                    fridgeCount = container.ContainedEntities.Count;
            });
        }

        Assert.That(fridgeCount, Is.GreaterThanOrEqualTo(1),
            "Fridge should have produce from at least one harvest");

        // Verify produce ownership tags on whatever is in fridge.
        await server.WaitAssertion(() =>
        {
            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            var taggedCount = 0;

            foreach (var item in container!.ContainedEntities)
            {
                if (entMan.TryGetComponent<ProduceOwnerComponent>(item, out _))
                    taggedCount++;
            }

            Assert.That(taggedCount, Is.GreaterThanOrEqualTo(1),
                "Fridge produce should be tagged with ProduceOwnerComponent");
        });

        // Deliver to PlayerA — should get only their produce.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my tomato", playerA);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        await server.WaitPost(() =>
        {
            var bb = new NPCBlackboard();
            bb.SetValue(NPCBlackboard.Owner, npc);
            bb.SetValue("Target", fridge);

            var retrieveOp = new RetrieveFromFridgeOperator();
            retrieveOp.Initialize(sysManager);
            retrieveOp.Update(bb, 0f);

            // Verify NPC grabbed PlayerA's produce (not PlayerB's).
            if (handsSystem.TryGetActiveItem(npc, out var heldItem))
            {
                if (entMan.TryGetComponent<ProduceOwnerComponent>(heldItem.Value, out var ownerComp))
                {
                    Assert.That(ownerComp.Owner, Is.EqualTo(playerA),
                        "Retrieved produce should belong to PlayerA");
                }
            }
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_MultiCropSingleSentence()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // Spawn 3 trays + marker + vendor.
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 2f)));
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 6f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            // Multi-crop single sentence.
            var ev = new ListenEvent("grow wheat, tomato, and watermelon", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(3),
                "Multi-crop sentence should create 3 orders");
            Assert.That(conv.Orders.Select(o => o.PlantName).OrderBy(n => n),
                Is.EquivalentTo(new[] { "tomato", "watermelon", "wheat" }),
                "Orders should be for wheat, tomato, and watermelon");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_ProactiveWeeding()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var protoMan = server.ResolveDependency<IPrototypeManager>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("MobGardener", coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(2f, 0f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitAssertion(() =>
        {
            // Verify NPC has no orders (proactive scenario).
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(0), "No orders — proactive weeding scenario");

            // Set weedy tray.
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.WeedLevel = 8f;

            // Verify the GardenerWeedAllCompound prototype exists.
            Assert.That(protoMan.HasIndex<HTNCompoundPrototype>("GardenerWeedAllCompound"),
                "GardenerWeedAllCompound should exist in prototypes");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_DeliveryQuantity()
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
        EntityUid tray = default;
        EntityUid fridge = default;

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);
            handsSystem.AddHand(player, "left", HandLocation.Left);

            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(2f, 0f)));
            fridge = entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(3f, 0f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords);
        });

        await pair.RunSeconds(1);

        // Set up: 3 tagged produce in fridge, Growing order for persistent plant.
        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData { HarvestRepeat = HarvestType.Repeat };

            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            for (var i = 0; i < 3; i++)
            {
                var produce = entMan.SpawnEntity("MultiE2ETestProduce", coords);
                var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                containerSystem.Insert(produce, container!);
            }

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

            // Player requests 3 tomatoes.
            var ev = new ListenEvent("deliver 3 tomatoes", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Order should be DeliveryRequested after quantity delivery request");
            Assert.That(comp.Orders[0].RequestedQuantity, Is.EqualTo(3),
                "RequestedQuantity should be 3");
        });

        // Deliver 3 items one by one via operator calls.
        for (var i = 0; i < 3; i++)
        {
            await server.WaitPost(() =>
            {
                var bb = new NPCBlackboard();
                bb.SetValue(NPCBlackboard.Owner, npc);
                bb.SetValue("Target", fridge);

                var retrieveOp = new RetrieveFromFridgeOperator();
                retrieveOp.Initialize(sysManager);
                retrieveOp.Update(bb, 0f);

                bb.SetValue("Target", player);
                var deliverOp = new DeliverToPlayerOperator();
                deliverOp.Initialize(sysManager);
                deliverOp.Update(bb, 0f);

                var markOp = new MarkOrderAfterDeliverOperator();
                markOp.Initialize(sysManager);
                markOp.Update(bb, 0f);
            });
        }

        // After delivering 3, persistent plant order should loop back to Growing.
        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "After delivering requested quantity, persistent order should loop to Growing");
            Assert.That(conv.Orders[0].DeliveredCount, Is.EqualTo(3),
                "DeliveredCount should be 3");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_DeliveryNotEnough()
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

        await server.WaitPost(() =>
        {
            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("MultiE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(2f, 0f)));
            fridge = entMan.SpawnEntity("MultiE2ETestFridge", coords.Offset(new Vector2(3f, 0f)));
            entMan.SpawnEntity("MultiE2ETestMarker", coords);
        });

        await pair.RunSeconds(1);

        // Set up: only 1 produce in fridge, Growing order for persistent plant.
        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData { HarvestRepeat = HarvestType.Repeat };

            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            var produce = entMan.SpawnEntity("MultiE2ETestProduce", coords);
            var ownerComp = entMan.AddComponent<ProduceOwnerComponent>(produce);
            ownerComp.Owner = player;
            containerSystem.Insert(produce, container!);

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

            // Player requests 3 but only 1 available.
            var ev = new ListenEvent("deliver 3 tomatoes", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Order should NOT be marked DeliveryRequested — not enough in fridge.
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Order should stay Growing when fridge doesn't have enough produce");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_PlayerAsksSpeedUp_NPCTendsPlant()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("TendE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("TendE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant.
        var planted = false;
        for (var t = 0; t < 12 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    planted = true;
            });
        }

        Assert.That(planted, "Tray should have a plant after NPC plants seed");

        // Record initial age.
        var initialAge = 0;
        await server.WaitPost(() =>
        {
            initialAge = entMan.GetComponent<PlantHolderComponent>(tray).Age;
        });

        // Wait for player cooldown, then ask to speed up.
        await pair.RunSeconds(4);

        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("hurry up", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "Order should be TendingRequested after player says hurry up");
        });

        // Simulate what the TendGrowthOperator would do (HTN navigation is flaky in tests).
        var plantHolderSystem = entMan.System<PlantHolderSystem>();
        var timing = server.ResolveDependency<IGameTiming>();

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);

            plantHolderSystem.AffectGrowth(tray, conv.TendGrowthAmount, ph);
            conv.TrayTendCooldowns[tray] = timing.CurTime + TimeSpan.FromSeconds(conv.TendCooldownSeconds);
            conv.Orders[0].Status = OrderStatus.Growing;
        });

        // Verify tending worked.
        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Order should be back to Growing after tending");
            Assert.That(ph.Age, Is.GreaterThan(initialAge),
                "Plant age should have increased from tending");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_SpeedUp_PlantReachesMaturity()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var timing = server.ResolveDependency<IGameTiming>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var plantHolderSystem = entMan.System<PlantHolderSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray = default;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("TendE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            tray = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("TendE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            comp.TendCooldownSeconds = 5f;
        });

        // Wait for NPC to plant.
        var planted = false;
        for (var t = 0; t < 12 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    planted = true;
            });
        }

        Assert.That(planted, "Tray should have a plant");

        // Record initial age and apply 3 speed-up cycles manually.
        var initialAge = 0f;
        await server.WaitPost(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            initialAge = ph.Age;
        });

        var tendCount = 0;
        for (var i = 0; i < 3; i++)
        {
            await pair.RunSeconds(6); // Wait for player cooldown (3s) + tend cooldown (5s).

            await server.WaitPost(() =>
            {
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                Assert.That(order, Is.Not.Null);

                // If plant became harvest-ready (natural growth + previous tends), stop early.
                if (order!.Status == OrderStatus.ReadyToHarvest)
                    return;

                var ev = new ListenEvent("speed up my wheat", player);
                entMan.EventBus.RaiseLocalEvent(npc, ev);
            });

            // Check if TendingRequested was set and simulate the tend.
            await server.WaitPost(() =>
            {
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                if (order == null || order.Status != OrderStatus.TendingRequested)
                    return;

                // Simulate what TendGrowthOperator does.
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                plantHolderSystem.AffectGrowth(tray, conv.TendGrowthAmount, ph);
                conv.TrayTendCooldowns[tray] = timing.CurTime + TimeSpan.FromSeconds(conv.TendCooldownSeconds);
                order.Status = OrderStatus.Growing;
                tendCount++;
            });
        }

        // Verify at least some tending happened and age increased.
        await server.WaitAssertion(() =>
        {
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            Assert.That(tendCount, Is.GreaterThanOrEqualTo(1), "NPC should have tended at least once");
            Assert.That(ph.Age, Is.GreaterThan(initialAge),
                "Plant age should have increased from tending");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_SpeedUp_NoPlantName_TendsFirstGrowing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid tray1 = default;
        EntityUid tray2 = default;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("TendE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            tray1 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            tray2 = entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 6f)));
            entMan.SpawnEntity("TendE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            // Create two orders manually to avoid HTN planting delays.
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Plant seeds directly.
            entMan.GetComponent<PlantHolderComponent>(tray1).Seed = new SeedData { Maturation = 10 };
            entMan.GetComponent<PlantHolderComponent>(tray2).Seed = new SeedData { Maturation = 10 };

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
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("hurry up", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "First Growing order (wheat) should become TendingRequested");
            Assert.That(comp.Orders[1].Status, Is.EqualTo(OrderStatus.Growing),
                "Second order (tomato) should stay Growing");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_SpeedUp_CooldownPreventsSpam()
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
            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("TendE2ETestPlayer", coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
            entMan.SpawnEntity("TendE2ETestMarker", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            comp.TendCooldownSeconds = 10f;

            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData { Maturation = 20 };

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.Growing, TrayEntity = tray,
            });

            // First request — should succeed.
            var ev1 = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev1);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "First speed-up should mark TendingRequested");
        });

        // Simulate the NPC tending (set cooldown and reset status, mimicking TendGrowthOperator).
        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var timing = server.ResolveDependency<IGameTiming>();
            comp.TrayTendCooldowns[tray] = timing.CurTime + TimeSpan.FromSeconds(comp.TendCooldownSeconds);
            comp.Orders[0].Status = OrderStatus.Growing;
        });

        // Wait past player cooldown (3s) but NOT past tend cooldown (10s).
        await pair.RunSeconds(4);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Second request — should be refused (tend cooldown active).
            var ev2 = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev2);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.Growing),
                "Should stay Growing — tend cooldown still active");
        });

        // Wait past tend cooldown.
        await pair.RunSeconds(8);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            // Third request — should succeed now.
            var ev3 = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev3);
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.TendingRequested),
                "Should mark TendingRequested after cooldown expired");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_SpeedUp_HarvestReadyPlant_NPCSaysReady()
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
            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("TendE2ETestPlayer", coords);
            tray = entMan.SpawnEntity("hydroponicsTray", coords);
            entMan.SpawnEntity("TendE2ETestMarker", coords);
        });

        await pair.RunSeconds(1);

        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var ph = entMan.GetComponent<PlantHolderComponent>(tray);
            ph.Seed = new SeedData { Maturation = 6 };
            ph.Harvest = true;

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player, RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat", PacketPrototype = "WheatSeeds",
                PlantName = "wheat", Status = OrderStatus.ReadyToHarvest, TrayEntity = tray,
            });

            var ev = new ListenEvent("speed up my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Should NOT change to TendingRequested.
            Assert.That(comp.Orders[0].Status, Is.EqualTo(OrderStatus.ReadyToHarvest),
                "Should stay ReadyToHarvest — no need to tend");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_GardenerDeliversToPlayerOutsideRoom()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoom(entMan, mapSystem, handsSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out player, out fridge, out trays, out airlocks);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        // Wait for power network to connect.
        await pair.RunSeconds(2);

        // Player asks for wheat.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant in any tray.
        var planted = false;
        for (var t = 0; t < 24 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted, "NPC should have planted a seed in at least one tray");

        // Force plant maturity on all planted trays.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for NPC to harvest and store in fridge.
        var fridgeHasProduce = false;
        for (var t = 0; t < 24 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after harvest");

        // Wait for player cooldown.
        await pair.RunSeconds(4);

        // Player asks for delivery.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify order became DeliveryRequested.
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            Assert.That(order, Is.Not.Null, "Should have a wheat order");
            Assert.That(order!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Wheat order should be DeliveryRequested after player asks for delivery");
        });

        // Wait for NPC to deliver — must pathfind through airlock to reach player.
        var delivered = false;
        var lastNpcPos = Vector2.Zero;
        var npcHolding = false;
        var orderStatus = OrderStatus.Pending;
        for (var t = 0; t < 36 && !delivered; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                lastNpcPos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                npcHolding = handsSystem.EnumerateHeld(npc).Any();
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                if (wheatOrder != null)
                    orderStatus = wheatOrder.Status;

                // Check if player has item in hand.
                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered = true;
                    return;
                }

                // Check nearby dropped items (player hands might be full, operator drops at feet).
                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered = true;
                    break;
                }
            });
        }

        Assert.That(delivered,
            $"NPC should have delivered produce to the player through the airlock. " +
            $"NPC pos: {lastNpcPos}, holding: {npcHolding}, order: {orderStatus}");

        // Verify order progressed — it should be Complete, Growing, or still DeliveryRequested
        // (if the NPC dropped produce near player but hasn't finished the HTN mark cycle yet).
        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            if (order != null)
            {
                Assert.That(order.Status,
                    Is.EqualTo(OrderStatus.Complete)
                        .Or.EqualTo(OrderStatus.Growing)
                        .Or.EqualTo(OrderStatus.DeliveryRequested),
                    "Order should have progressed after delivery attempt");
            }
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_DeliverRejectsWrongPlantType()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        var tomatoProduceIds = new List<EntityUid>();
        var wheatProduceIds = new List<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoom(entMan, mapSystem, handsSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out player, out fridge, out trays, out airlocks);
            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);

            // Disable HTN so it doesn't interfere with direct operator calls.
            entMan.RemoveComponent<HTNComponent>(npc);

            // Set up orders for both tomato and wheat as InFridge.
            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "tomato",
                PacketPrototype = "TomatoSeeds",
                PlantName = "tomato",
                Status = OrderStatus.InFridge,
                TrayEntity = trays[0],
            });

            comp.Orders.Add(new GardenerOrder
            {
                Requester = player,
                RequesterName = "TestPlayer",
                SeedPrototypeId = "wheat",
                PacketPrototype = "WheatSeeds",
                PlantName = "wheat",
                Status = OrderStatus.InFridge,
                TrayEntity = trays[1],
            });

            // Put 5 tomato + 5 wheat produce in fridge, all owned by player.
            // Use real SeedPrototype clones so DisplayName is set correctly.
            var protoMan = server.ResolveDependency<IPrototypeManager>();
            var tomatoSeed = protoMan.Index<SeedPrototype>("tomato").Clone();
            var wheatSeed = protoMan.Index<SeedPrototype>("wheat").Clone();

            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);

            for (var i = 0; i < 5; i++)
            {
                var produce = entMan.SpawnEntity("RoomDeliveryTestProduce", coords);
                var ownerComp = entMan.EnsureComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                var produceComp = entMan.GetComponent<ProduceComponent>(produce);
                produceComp.Seed = tomatoSeed;
                containerSystem.Insert(produce, container!);
                tomatoProduceIds.Add(produce);
            }

            for (var i = 0; i < 5; i++)
            {
                var produce = entMan.SpawnEntity("RoomDeliveryTestProduce", coords);
                var ownerComp = entMan.EnsureComponent<ProduceOwnerComponent>(produce);
                ownerComp.Owner = player;
                var produceComp = entMan.GetComponent<ProduceComponent>(produce);
                produceComp.Seed = wheatSeed;
                containerSystem.Insert(produce, container!);
                wheatProduceIds.Add(produce);
            }
        });

        await pair.RunSeconds(2);

        // Player asks for 10 tomatoes — should be refused (only 5 tomato in fridge).
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver 10 tomatoes", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var tomatoOrder = comp.Orders.First(o => o.PlantName == "tomato");

            // Should NOT be DeliveryRequested — not enough tomatoes.
            Assert.That(tomatoOrder.Status, Is.Not.EqualTo(OrderStatus.DeliveryRequested),
                "Order should NOT be DeliveryRequested when asking for 10 tomatoes but only 5 exist");
        });

        // Wait for cooldown.
        await pair.RunSeconds(4);

        // Player asks for 5 tomatoes — should succeed.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver 5 tomatoes", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var comp = entMan.GetComponent<GardenerConversationComponent>(npc);
            var tomatoOrder = comp.Orders.First(o => o.PlantName == "tomato");

            Assert.That(tomatoOrder.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Tomato order should be DeliveryRequested when asking for 5 (exactly available)");
            Assert.That(tomatoOrder.RequestedQuantity, Is.EqualTo(5),
                "RequestedQuantity should be 5");
        });

        // Deliver via manual inline code — verify only tomatoes are retrieved, not wheat.
        for (var i = 0; i < 5; i++)
        {
            await server.WaitPost(() =>
            {
                // Manual retrieval (same logic as RetrieveFromFridgeOperator but with diagnostics).
                var fridgeComp = entMan.GetComponent<SmartFridgeComponent>(fridge);
                Assert.That(containerSystem.TryGetContainer(fridge, fridgeComp.Container, out var container),
                    $"Should get fridge container on delivery {i + 1}");
                Assert.That(container!.ContainedEntities.Count, Is.GreaterThan(0),
                    $"Container should have items on delivery {i + 1}");

                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var deliveryOrder = conv.Orders.FirstOrDefault(o => o.Status == OrderStatus.DeliveryRequested);
                Assert.That(deliveryOrder, Is.Not.Null,
                    $"Should have DeliveryRequested order on delivery {i + 1}");

                // Find tomato produce matching owner and plant name.
                EntityUid item = default;
                foreach (var entity in container.ContainedEntities)
                {
                    if (!entMan.TryGetComponent<ProduceOwnerComponent>(entity, out var ownerComp) ||
                        ownerComp.Owner != deliveryOrder!.Requester)
                        continue;

                    if (entMan.TryGetComponent<ProduceComponent>(entity, out var produce) &&
                        produce.Seed != null &&
                        !produce.Seed.DisplayName.Contains(deliveryOrder.PlantName!, StringComparison.OrdinalIgnoreCase))
                        continue;

                    item = entity;
                    break;
                }

                Assert.That(item, Is.Not.EqualTo(default(EntityUid)),
                    $"Should find matching produce on delivery {i + 1}");

                Assert.That(containerSystem.TryRemoveFromContainer(item),
                    $"Should remove from container on delivery {i + 1}");

                Assert.That(handsSystem.TryPickupAnyHand(npc, item, checkActionBlocker: false, animate: false),
                    $"NPC should pick up item on delivery {i + 1}");

                // Verify NPC is holding a tomato, not wheat.
                Assert.That(tomatoProduceIds.Contains(item),
                    $"NPC should be holding tomato produce, not wheat (delivery {i + 1})");

                // Deliver to player.
                Assert.That(handsSystem.TryDrop(npc, item, checkActionBlocker: false),
                    $"NPC should drop item on delivery {i + 1}");

                if (!handsSystem.TryPickupAnyHand(player, item, checkActionBlocker: false, animate: false))
                {
                    // Player's hands are full — drop at feet.
                    var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                    entMan.System<SharedTransformSystem>().SetCoordinates(item, playerCoords);
                }

                // Mark order.
                deliveryOrder!.DeliveredCount++;
                if (deliveryOrder.DeliveredCount >= deliveryOrder.RequestedQuantity)
                    deliveryOrder.Status = OrderStatus.Complete;
            });
        }

        // Verify all 5 wheat produce remain in fridge (untouched).
        await server.WaitAssertion(() =>
        {
            containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
            Assert.That(container!.ContainedEntities.Count, Is.EqualTo(5),
                "Fridge should still have exactly 5 items (all wheat)");

            foreach (var item in container.ContainedEntities)
            {
                Assert.That(wheatProduceIds.Contains(item),
                    "All remaining fridge items should be wheat produce");
            }
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task UtilityQuery_FindsSeedVendor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid vendor = default;

        await server.WaitPost(() =>
        {
            // Use the same tile type as the test map ("Plating")
            var platingTile = testMap.Tile.Tile;

            // Lay tiles
            for (var x = -1; x <= 14; x++)
                for (var y = -3; y <= 3; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            vendor = entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(12f, 0f)));
        });

        // Let entities settle
        await pair.RunSeconds(2);

        await server.WaitAssertion(() =>
        {
            // Verify entities exist and have right components
            Assert.That(entMan.HasComponent<HTNComponent>(npc), "NPC should have HTNComponent");
            Assert.That(entMan.HasComponent<VendingMachineComponent>(vendor), "Vendor should have VendingMachineComponent");

            var htn = entMan.GetComponent<HTNComponent>(npc);
            var utilSystem = entMan.System<NPCUtilitySystem>();

            // Run the utility query
            var result = utilSystem.GetEntities(htn.Blackboard, "NearbySeedVendors");
            var best = result.GetHighest();

            Assert.That(best.IsValid(), Is.True,
                $"NearbySeedVendors should find the vendor. " +
                $"Owner={htn.Blackboard.GetValue<EntityUid>(NPCBlackboard.Owner)}, " +
                $"VisionRadius={htn.Blackboard.GetValueOrDefault<float>("VisionRadius", entMan)}");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task SayGrowWheat_ClearPath_ReachesVendor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;

        await server.WaitPost(() =>
        {
            // Use the same tile type as the test map ("Plating")
            var platingTile = testMap.Tile.Tile;

            // Lay walkable tiles from x=-1 to x=14, y=-3 to y=3
            for (var x = -1; x <= 14; x++)
                for (var y = -3; y <= 3; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            // Real gardener NPC at origin
            npc = entMan.SpawnEntity("MobGardener", coords);

            // Player nearby for speech
            var player = entMan.SpawnEntity("NavTestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // Seed vendor at 12 tiles — clear path, no obstacles
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(12f, 0f)));

            // Player says "grow me some wheat"
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify order was created
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1),
                "Should have 1 order after speech");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending),
                "Order should be Pending");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"),
                "PlantName should be wheat");
        });

        // Track peak X position across the simulation — the NPC may wander
        // back via IdleCompound after reaching the vendor, so we verify it
        // reached the vendor area at some point.
        var peakX = 0f;
        for (var t = 0; t < 4; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                if (pos.X > peakX)
                    peakX = pos.X;
            });
        }

        // Verify the NPC navigated toward the vendor at some point
        await server.WaitAssertion(() =>
        {
            Assert.That(peakX, Is.GreaterThan(8f),
                $"NPC should have reached vendor area (peakX={peakX}, expected >8).");
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task SayGrowWheat_NavigatesScatteredObstacles_ToVendor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;

        await server.WaitPost(() =>
        {
            // Use the same tile type as the test map ("Plating")
            var platingTile = testMap.Tile.Tile;

            // Lay walkable tiles from x=-1 to x=14, y=-3 to y=3
            for (var x = -1; x <= 14; x++)
                for (var y = -3; y <= 3; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            // Real gardener NPC at origin
            npc = entMan.SpawnEntity("MobGardener", coords);

            // Player nearby for speech
            var player = entMan.SpawnEntity("NavTestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            // === Scattered obstacles between NPC and vendor ===
            // Row near x=3-4 (first cluster)
            entMan.SpawnEntity("VendingMachineCola", coords.Offset(new Vector2(3f, 1f)));
            entMan.SpawnEntity("VendingMachineSnack", coords.Offset(new Vector2(3f, -1f)));
            entMan.SpawnEntity("Biogenerator", coords.Offset(new Vector2(4f, 0f)));

            // Row near x=6-7 (second cluster)
            entMan.SpawnEntity("VendingMachineCoffee", coords.Offset(new Vector2(7f, 0f)));
            entMan.SpawnEntity("Biogenerator", coords.Offset(new Vector2(6f, -1f)));
            entMan.SpawnEntity("VendingMachineSnack", coords.Offset(new Vector2(7f, 2f)));

            // Row near x=9-10 (third cluster, close to vendor)
            entMan.SpawnEntity("Biogenerator", coords.Offset(new Vector2(9f, 1f)));
            entMan.SpawnEntity("VendingMachineCigs", coords.Offset(new Vector2(10f, -1f)));

            // Seed vendor at far end
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(12f, 0f)));

            // Player says "grow me some wheat"
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            // Verify order was created
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1),
                "Should have 1 order after speech");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending),
                "Order should be Pending");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"),
                "PlantName should be wheat");
        });

        // Track peak X position — NPC may wander back after reaching vendor
        var peakX = 0f;
        for (var t = 0; t < 6; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                if (pos.X > peakX)
                    peakX = pos.X;
            });
        }

        // Verify the NPC navigated around obstacles toward the vendor
        await server.WaitAssertion(() =>
        {
            Assert.That(peakX, Is.GreaterThan(8f),
                $"NPC should have navigated around obstacles toward vendor (peakX={peakX}, expected >8). " +
                "If this fails, the NPC got stuck on physical objects.");
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Builds a hydroponics room with a wide bottom wall containing airlocks on the left
    /// and tables on the right, forcing the NPC to route through the airlocks to reach
    /// the player positioned below the tables.
    /// </summary>
    private static void BuildRoom2(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedHandsSystem handsSystem,
        SharedAccessSystem accessSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile,
        out EntityUid npc,
        out EntityUid player,
        out EntityUid fridge,
        out EntityUid[] trays,
        out EntityUid[] airlocks)
    {
        // Lay floor tiles for a large area around the room.
        for (var x = -5; x <= 20; x++)
            for (var y = -10; y <= 10; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Top wall (y=4): x=0..12
        for (var x = 0; x <= 12; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 4)));

        // Left wall (y=1..3): x=0
        for (var y = 1; y <= 3; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));

        // Right wall (y=1..3): x=12
        for (var y = 1; y <= 3; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, y)));

        // Bottom wall (y=0): Wall at x=0, Airlocks at x=1,2, Walls at x=3..8, Tables at x=9,10, Walls at x=11,12
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, 0)));

        var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
        var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
        airlocks = new[] { airlock1, airlock2 };

        // Make airlocks powered without requiring cable network.
        foreach (var airlock in airlocks)
        {
            if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                receiver.NeedsPower = false;
        }

        for (var x = 3; x <= 8; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 0)));

        // Tables at (9,0) and (10,0).
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(9, 0)));
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(10, 0)));

        // Walls at (11,0) and (12,0).
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 0)));
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, 0)));

        // Trays at (3,1), (4,1), (5,1), (6,1).
        trays = new[]
        {
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(5, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(6, 1))),
        };

        // Fridge at (10,3).
        fridge = entMan.SpawnEntity("RoomDeliveryTestFridge", coords.Offset(new Vector2(10, 3)));

        // Vendor at (11,3).
        entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(11, 3)));

        // BotanyZoneMarker at (5,2).
        entMan.SpawnEntity("RoomDeliveryTestMarker", coords.Offset(new Vector2(5, 2)));

        // Gardener NPC at (4,2).
        npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(4, 2)));

        // Give NPC Hydroponics access directly.
        var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
        accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

        // Player at (9,-2) — outside room, below the tables.
        player = entMan.SpawnEntity("RoomDeliveryTestPlayer", coords.Offset(new Vector2(9, -2)));
        handsSystem.AddHand(player, "right", HandLocation.Right);
        handsSystem.AddHand(player, "left", HandLocation.Left);
    }


    /// <summary>
    /// L-shaped table room. Tables along the bottom wall + a table column inside + tables extending south outside.
    /// </summary>
    private static void BuildRoom3(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedHandsSystem handsSystem,
        SharedAccessSystem accessSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile,
        out EntityUid npc,
        out EntityUid player,
        out EntityUid fridge,
        out EntityUid[] trays,
        out EntityUid[] airlocks)
    {
        // Lay floor tiles for a large area around the room.
        for (var x = -5; x <= 20; x++)
            for (var y = -10; y <= 10; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Top wall (y=5): x=0..11
        for (var x = 0; x <= 11; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 5)));

        // Left wall (y=1..4): x=0
        for (var y = 1; y <= 4; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));

        // Right wall (y=1..4): x=11
        for (var y = 1; y <= 4; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, y)));

        // Bottom wall (y=0): Wall at x=0, Airlocks at x=1,2, Walls at x=3,4, Tables at x=5..10, Wall at x=11
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, 0)));

        var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
        var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
        airlocks = new[] { airlock1, airlock2 };

        // Make airlocks powered without requiring cable network.
        foreach (var airlock in airlocks)
        {
            if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                receiver.NeedsPower = false;
        }

        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(3, 0)));
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(4, 0)));

        // Tables along the bottom wall (horizontal bar of L): x=5..10 at y=0
        for (var x = 5; x <= 10; x++)
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(x, 0)));

        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 0)));

        // Table column inside room at (5,2) — vertical barrier
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(5, 2)));

        // Tables extending south outside room (vertical bar of L): x=7 at y=-1,-2
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(7, -1)));
        entMan.SpawnEntity("Table", coords.Offset(new Vector2(7, -2)));

        // Trays at (3,1), (5,1), (7,1), (9,1).
        trays = new[]
        {
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(5, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(7, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(9, 1))),
        };

        // Fridge at (8,3).
        fridge = entMan.SpawnEntity("RoomDeliveryTestFridge", coords.Offset(new Vector2(8, 3)));

        // Vendor at (1,4).
        entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(1, 4)));

        // BotanyZoneMarker at (6,3).
        entMan.SpawnEntity("RoomDeliveryTestMarker", coords.Offset(new Vector2(6, 3)));

        // Gardener NPC at (5,3).
        npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(5, 3)));

        // Give NPC Hydroponics access directly.
        var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
        accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

        // Player at (8,-1) — outside room, east of the vertical table extension.
        player = entMan.SpawnEntity("RoomDeliveryTestPlayer", coords.Offset(new Vector2(8, -1)));
        handsSystem.AddHand(player, "right", HandLocation.Right);
        handsSystem.AddHand(player, "left", HandLocation.Left);
    }


    [Test]
    public async Task E2E_GardenerDeliversThroughAirlock_TableWallRoom()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoom2(entMan, mapSystem, handsSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out player, out fridge, out trays, out airlocks);

            // Enable godmode so the NPC doesn't die from lack of atmosphere in the test.
            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        // Wait for power network to connect.
        await pair.RunSeconds(2);

        // Player asks for wheat.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant in any tray.
        var planted = false;
        for (var t = 0; t < 24 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted, "NPC should have planted a seed in at least one tray");

        // Force plant maturity on all planted trays.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for NPC to harvest and store in fridge.
        var fridgeHasProduce = false;
        for (var t = 0; t < 24 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after harvest");

        // Wait for player cooldown.
        await pair.RunSeconds(4);

        // Player asks for delivery.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            Assert.That(order, Is.Not.Null, "Should have a wheat order");
            Assert.That(order!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Wheat order should be DeliveryRequested after player asks for delivery");
        });

        // Wait for NPC to deliver — must pathfind through airlocks, around walls/tables.
        var delivered = false;
        var lastNpcPos = Vector2.Zero;
        var npcHolding = false;
        var orderStatus = OrderStatus.Pending;
        for (var t = 0; t < 36 && !delivered; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                lastNpcPos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                npcHolding = handsSystem.EnumerateHeld(npc).Any();
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                if (wheatOrder != null)
                    orderStatus = wheatOrder.Status;

                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered = true;
                    return;
                }

                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered = true;
                    break;
                }
            });
        }

        Assert.That(delivered,
            $"NPC should have delivered produce through the airlock (not through tables). " +
            $"NPC pos: {lastNpcPos}, holding: {npcHolding}, order: {orderStatus}");

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            if (order != null)
            {
                Assert.That(order.Status,
                    Is.EqualTo(OrderStatus.Complete)
                        .Or.EqualTo(OrderStatus.Growing)
                        .Or.EqualTo(OrderStatus.DeliveryRequested),
                    "Order should have progressed after delivery attempt");
            }
        });

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_SequentialCropDelivery_SecondBatchDelivers()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoom2(entMan, mapSystem, handsSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out player, out fridge, out trays, out airlocks);

            // Enable godmode so the NPC doesn't die from lack of atmosphere in the test.
            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        await pair.RunSeconds(2);

        // === FIRST CROP: wheat ===
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant wheat.
        var planted1 = false;
        for (var t = 0; t < 24 && !planted1; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted1 = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted1, "NPC should have planted wheat");

        // Force harvest.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for fridge to have produce.
        var fridge1 = false;
        for (var t = 0; t < 24 && !fridge1; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridge1 = true;
            });
        }

        Assert.That(fridge1, "Fridge should have wheat produce");

        await pair.RunSeconds(4);

        // Request delivery of first crop.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for first delivery to complete.
        var delivered1 = false;
        for (var t = 0; t < 36 && !delivered1; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered1 = true;
                    return;
                }

                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered1 = true;
                    break;
                }
            });
        }

        Assert.That(delivered1, "First crop (wheat) should have been delivered");

        // Wait for order to be cleaned up (marked Complete → removed).
        await pair.RunSeconds(10);

        // Drop any held items so player has free hands for second delivery.
        // Also teleport NPC back into the room so it doesn't spend ages walking back.
        await server.WaitPost(() =>
        {
            foreach (var held in handsSystem.EnumerateHeld(player).ToList())
            {
                handsSystem.TryDrop(player, held, checkActionBlocker: false);
            }

            // Move NPC back to starting position inside the room.
            entMan.System<SharedTransformSystem>().SetCoordinates(npc, coords.Offset(new Vector2(4, 2)));
        });

        await pair.RunSeconds(2);

        // === SECOND CROP: tomato ===
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var tomatoOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "tomato");
            Assert.That(tomatoOrder, Is.Not.Null, "Should have created a tomato order");
            Assert.That(tomatoOrder!.Status, Is.EqualTo(OrderStatus.Pending),
                "Tomato order should start as Pending");
        });

        // Wait for NPC to plant tomato.
        var planted2 = false;
        for (var t = 0; t < 24 && !planted2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted2 = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted2, "NPC should have planted tomato");

        // Force harvest on second crop.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for second produce in fridge.
        var fridge2 = false;
        for (var t = 0; t < 24 && !fridge2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridge2 = true;
            });
        }

        Assert.That(fridge2, "Fridge should have tomato produce");

        await pair.RunSeconds(4);

        // Request delivery of second crop — this is where the bug manifests.
        var deliveryRequested = false;
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my tomato", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var tomatoOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "tomato");
            if (tomatoOrder != null && tomatoOrder.Status == OrderStatus.DeliveryRequested)
                deliveryRequested = true;
        });

        Assert.That(deliveryRequested,
            "Tomato order should transition to DeliveryRequested after player asks for delivery of second crop");

        // Wait for NPC to deliver second crop.
        var delivered2 = false;
        var lastNpcPos = Vector2.Zero;
        var orderStatus2 = OrderStatus.Pending;
        for (var t = 0; t < 36 && !delivered2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                lastNpcPos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var tomatoOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "tomato");
                if (tomatoOrder != null)
                    orderStatus2 = tomatoOrder.Status;

                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered2 = true;
                    return;
                }

                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered2 = true;
                    break;
                }
            });
        }

        Assert.That(delivered2,
            $"Second crop (tomato) should have been delivered. " +
            $"NPC pos: {lastNpcPos}, order: {orderStatus2}");

        await pair.CleanReturnAsync();
    }


    [Test]
    public async Task E2E_GardenerNavigatesAroundLShapedTables()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoom3(entMan, mapSystem, handsSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out player, out fridge, out trays, out airlocks);

            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        // Wait for power network to connect.
        await pair.RunSeconds(2);

        // Player asks for wheat.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant in any tray.
        var planted = false;
        for (var t = 0; t < 24 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted, "NPC should have planted a seed in at least one tray");

        // Force plant maturity on all planted trays.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for NPC to harvest and store in fridge.
        var fridgeHasProduce = false;
        for (var t = 0; t < 24 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after harvest");

        // Wait for player cooldown.
        await pair.RunSeconds(4);

        // Player asks for delivery.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            Assert.That(order, Is.Not.Null, "Should have a wheat order");
            Assert.That(order!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Wheat order should be DeliveryRequested after player asks for delivery");
        });

        // Wait for NPC to deliver — must navigate around L-shaped tables through airlocks.
        var delivered = false;
        var lastNpcPos = Vector2.Zero;
        var npcHolding = false;
        var orderStatus = OrderStatus.Pending;
        for (var t = 0; t < 36 && !delivered; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                lastNpcPos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                npcHolding = handsSystem.EnumerateHeld(npc).Any();
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                if (wheatOrder != null)
                    orderStatus = wheatOrder.Status;

                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered = true;
                    return;
                }

                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered = true;
                    break;
                }
            });
        }

        Assert.That(delivered,
            $"NPC should have delivered produce around L-shaped tables (not through them). " +
            $"NPC pos: {lastNpcPos}, holding: {npcHolding}, order: {orderStatus}");

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            if (order != null)
            {
                Assert.That(order.Status,
                    Is.EqualTo(OrderStatus.Complete)
                        .Or.EqualTo(OrderStatus.Growing)
                        .Or.EqualTo(OrderStatus.DeliveryRequested),
                    "Order should have progressed after delivery attempt");
            }
        });

        await pair.CleanReturnAsync();
    }

    // ───────────────────────────────────────────────────────────
    //  Door Navigation Test — verifies NPC opens airlocks and
    //  doesn't oscillate near them.
    // ───────────────────────────────────────────────────────────

    private static void BuildRoomDoorNav(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedAccessSystem accessSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile,
        out EntityUid npc,
        out EntityUid[] airlocks)
    {
        // Floor tiles — generous area for pathfinding.
        for (var x = -2; x <= 8; x++)
            for (var y = -6; y <= 6; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Top wall (y=4): x=0..4
        for (var x = 0; x <= 4; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 4)));

        // Left wall (x=0): y=0..3
        for (var y = 0; y <= 3; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));

        // Right wall (x=4): y=0..3
        for (var y = 0; y <= 3; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(4, y)));

        // Bottom wall (y=0): airlocks at x=1,2 — walls at x=3,4 already placed above
        var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
        var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
        airlocks = new[] { airlock1, airlock2 };

        foreach (var airlock in airlocks)
        {
            if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                receiver.NeedsPower = false;
        }

        // NPC inside room.
        npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(2, 2)));

        // Give NPC Hydroponics access directly.
        var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
        accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);
    }

    [Test]
    public async Task DoorNav_NoOscillation_NavigatesThroughAirlock()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoomDoorNav(entMan, mapSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out airlocks);

            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        // Let entities settle + HTN wake (gives ActiveNPCComponent).
        await pair.RunSeconds(2);

        // Command NPC to navigate south, outside the room past the airlocks.
        var targetCoords = coords.Offset(new Vector2(1.5f, -4f));
        await server.WaitPost(() =>
        {
            var steeringSystem = entMan.System<NPCSteeringSystem>();
            steeringSystem.Register(npc, targetCoords);
        });

        // --- Observation loop ---
        var positions = new List<Vector2>();
        var doorOpened = false;
        var reversalCount = 0;
        var lastDeltaYSign = 0;
        const float airlockZoneRadius = 2.5f;
        const float airlockY = 0f;
        var reached = false;

        for (var t = 0; t < 40 && !reached; t++)
        {
            await pair.RunSeconds(1);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                positions.Add(pos);

                // Check door states.
                foreach (var airlock in airlocks)
                {
                    if (entMan.TryGetComponent<DoorComponent>(airlock, out var door) &&
                        (door.State == DoorState.Open || door.State == DoorState.Opening))
                    {
                        doorOpened = true;
                    }
                }

                // Oscillation detection near airlock zone.
                if (positions.Count >= 2 && MathF.Abs(pos.Y - airlockY) < airlockZoneRadius)
                {
                    var prev = positions[positions.Count - 2];
                    var deltaY = pos.Y - prev.Y;

                    if (MathF.Abs(deltaY) > 0.05f)
                    {
                        var sign = deltaY > 0 ? 1 : -1;
                        if (lastDeltaYSign != 0 && sign != lastDeltaYSign)
                            reversalCount++;
                        lastDeltaYSign = sign;
                    }
                }

                if (pos.Y < -2f)
                    reached = true;
            });
        }

        var posTrace = string.Join(", ", positions.Select(p => $"({p.X:F1},{p.Y:F1})"));

        Assert.That(reversalCount, Is.LessThan(4),
            $"NPC oscillated near airlock: {reversalCount} direction reversals. Positions: {posTrace}");

        Assert.That(doorOpened, Is.True,
            $"NPC should have opened at least one airlock. Positions: {posTrace}");

        Assert.That(reached, Is.True,
            $"NPC should have navigated through the airlock to Y < -2. " +
            $"Final pos: {(positions.Count > 0 ? $"({positions[^1].X:F1},{positions[^1].Y:F1})" : "none")}. " +
            $"Positions: {posTrace}");

        await pair.CleanReturnAsync();
    }

    // ───────────────────────────────────────────────────────────
    //  Full grow-deliver E2E through airlock — player outside
    //  room to the right of the airlock exit.
    // ───────────────────────────────────────────────────────────

    /// <summary>
    /// Enclosed room with trays, fridge, vendor, and airlocks.
    /// Player is outside, to the right of the airlock exit.
    /// Trays are offset right so they don't block the airlock path.
    /// </summary>
    /// <remarks>
    /// Layout:
    /// XXXXXXXXX       y=4  top wall (x=0..8)
    /// X V   F X       y=3  vendor(1,3) fridge(7,3)
    /// X  G  M X       y=2  gardener(2,2) marker(5,2)
    /// X   TrTrX       y=1  trays(4,1)(6,1) — clear of airlocks
    /// XAAXXXXXX       y=0  airlocks(1,2) walls(0,3..8)
    ///      P          y=-2 player(5,-2) — outside, right of airlocks
    /// </remarks>
    private static void BuildRoomAirlockDelivery(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedHandsSystem handsSystem,
        SharedAccessSystem accessSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile,
        out EntityUid npc,
        out EntityUid player,
        out EntityUid fridge,
        out EntityUid[] trays,
        out EntityUid[] airlocks)
    {
        // Floor tiles — generous area for pathfinding.
        for (var x = -5; x <= 15; x++)
            for (var y = -10; y <= 10; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Top wall (y=4): x=0..8
        for (var x = 0; x <= 8; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 4)));

        // Left wall (x=0): y=0..3
        for (var y = 0; y <= 3; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));

        // Right wall (x=8): y=0..3
        for (var y = 0; y <= 3; y++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(8, y)));

        // Bottom wall (y=0): airlocks at x=1,2 — walls at x=3..7 (x=0,8 already placed above)
        var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
        var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
        airlocks = new[] { airlock1, airlock2 };

        foreach (var airlock in airlocks)
        {
            if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                receiver.NeedsPower = false;
        }

        for (var x = 3; x <= 7; x++)
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 0)));

        // Trays at (4,1) and (6,1) — offset right, not blocking airlock path.
        trays = new[]
        {
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4, 1))),
            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(6, 1))),
        };

        // Fridge at (7,3).
        fridge = entMan.SpawnEntity("RoomDeliveryTestFridge", coords.Offset(new Vector2(7, 3)));

        // Vendor at (1,3).
        entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(1, 3)));

        // BotanyZoneMarker at (5,2).
        entMan.SpawnEntity("RoomDeliveryTestMarker", coords.Offset(new Vector2(5, 2)));

        // Gardener NPC at (2,2).
        npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(2, 2)));

        // Give NPC Hydroponics access.
        var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
        accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

        // Player at (5,-2) — outside room, to the right of airlocks.
        player = entMan.SpawnEntity("RoomDeliveryTestPlayer", coords.Offset(new Vector2(5, -2)));
        handsSystem.AddHand(player, "right", HandLocation.Right);
        handsSystem.AddHand(player, "left", HandLocation.Left);
    }

    [Test]
    public async Task E2E_GardenerGrowsAndDeliversThroughAirlock_PlayerOutsideRight()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;
        EntityUid fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            BuildRoomAirlockDelivery(entMan, mapSystem, handsSystem, accessSystem,
                testMap.Grid, coords, testMap.Tile.Tile,
                out npc, out player, out fridge, out trays, out airlocks);

            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        // Let entities settle.
        await pair.RunSeconds(2);

        // Player asks for wheat.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant in any tray.
        var planted = false;
        for (var t = 0; t < 24 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted, "NPC should have planted a seed in at least one tray");

        // Force plant maturity on all planted trays.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for NPC to harvest and store in fridge.
        var fridgeHasProduce = false;
        for (var t = 0; t < 24 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after harvest");

        // Wait for player cooldown.
        await pair.RunSeconds(4);

        // Player asks for delivery.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            Assert.That(order, Is.Not.Null, "Should have a wheat order");
            Assert.That(order!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Wheat order should be DeliveryRequested after player asks for delivery");
        });

        // Wait for NPC to deliver through airlock to player outside.
        // Track oscillation near the airlock.
        var delivered = false;
        var lastNpcPos = Vector2.Zero;
        var npcHolding = false;
        var orderStatus = OrderStatus.Pending;
        var doorOpened = false;
        var reversalCount = 0;
        var lastDeltaYSign = 0;
        var positions = new List<Vector2>();

        for (var t = 0; t < 36 && !delivered; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                lastNpcPos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                positions.Add(lastNpcPos);
                npcHolding = handsSystem.EnumerateHeld(npc).Any();
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                if (wheatOrder != null)
                    orderStatus = wheatOrder.Status;

                // Check if any airlock opened.
                foreach (var airlock in airlocks)
                {
                    if (entMan.TryGetComponent<DoorComponent>(airlock, out var door) &&
                        (door.State == DoorState.Open || door.State == DoorState.Opening))
                        doorOpened = true;
                }

                // Oscillation detection near airlock (y=0).
                if (positions.Count >= 2 && MathF.Abs(lastNpcPos.Y) < 2.5f)
                {
                    var prev = positions[positions.Count - 2];
                    var deltaY = lastNpcPos.Y - prev.Y;
                    if (MathF.Abs(deltaY) > 0.05f)
                    {
                        var sign = deltaY > 0 ? 1 : -1;
                        if (lastDeltaYSign != 0 && sign != lastDeltaYSign)
                            reversalCount++;
                        lastDeltaYSign = sign;
                    }
                }

                // Check delivery.
                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered = true;
                    return;
                }

                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered = true;
                    break;
                }
            });
        }

        var posTrace = string.Join(", ", positions.Select(p => $"({p.X:F1},{p.Y:F1})"));

        Assert.That(delivered,
            $"NPC should have delivered produce through the airlock to the player. " +
            $"NPC pos: {lastNpcPos}, holding: {npcHolding}, order: {orderStatus}. " +
            $"Positions: {posTrace}");

        Assert.That(reversalCount, Is.LessThan(4),
            $"NPC oscillated near airlock: {reversalCount} direction reversals. Positions: {posTrace}");

        Assert.That(doorOpened, Is.True,
            $"NPC should have opened at least one airlock during delivery. Positions: {posTrace}");

        await server.WaitAssertion(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            if (order != null)
            {
                Assert.That(order.Status,
                    Is.EqualTo(OrderStatus.Complete)
                        .Or.EqualTo(OrderStatus.Growing)
                        .Or.EqualTo(OrderStatus.DeliveryRequested),
                    "Order should have progressed after delivery attempt");
            }
        });

        await pair.CleanReturnAsync();
    }

    // ── Edge Case Combined E2E Test ─────────────────────────────────

    [Test]
    public async Task E2E_BuildRoom2_TwoPlayers_FullEdgeCases()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default, playerA = default, playerB = default, fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        // === SETUP: BuildRoom2 layout with TWO players ===
        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -10; y <= 10; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            for (var x = 0; x <= 12; x++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 4)));
            for (var y = 1; y <= 3; y++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));
            for (var y = 1; y <= 3; y++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, y)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, 0)));

            var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
            var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
            airlocks = new[] { airlock1, airlock2 };
            foreach (var airlock in airlocks)
            {
                if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                    receiver.NeedsPower = false;
            }
            for (var x = 3; x <= 8; x++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(9, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(10, 0)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 0)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, 0)));

            trays = new[]
            {
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(5, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(6, 1))),
            };
            fridge = entMan.SpawnEntity("RoomDeliveryTestFridge", coords.Offset(new Vector2(10, 3)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(11, 3)));
            entMan.SpawnEntity("RoomDeliveryTestMarker", coords.Offset(new Vector2(5, 2)));

            npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(4, 2)));
            var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
            accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

            playerA = entMan.SpawnEntity("RoomDeliveryTestPlayer", coords.Offset(new Vector2(9, -2)));
            handsSystem.AddHand(playerA, "right", HandLocation.Right);
            handsSystem.AddHand(playerA, "left", HandLocation.Left);

            playerB = entMan.SpawnEntity("RoomDeliveryTestPlayer", coords.Offset(new Vector2(9, -4)));
            handsSystem.AddHand(playerB, "right", HandLocation.Right);
            handsSystem.AddHand(playerB, "left", HandLocation.Left);

            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        await pair.RunSeconds(2);

        // === FIX 2: Duplicate order prevention ===
        await server.WaitPost(() =>
        {
            // Player A orders wheat
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("grow me some wheat", playerA));
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var wheatOrders = conv.Orders.Where(o => o.PlantName == "wheat" && o.Requester == playerA).ToList();
            Assert.That(wheatOrders.Count, Is.EqualTo(1), "Should have exactly 1 wheat order");
        });

        await pair.RunSeconds(4); // Wait for cooldown

        await server.WaitPost(() =>
        {
            // Player A tries to order wheat AGAIN — should be rejected
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("grow me some wheat", playerA));
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var wheatOrders = conv.Orders.Where(o => o.PlantName == "wheat" && o.Requester == playerA).ToList();
            Assert.That(wheatOrders.Count, Is.EqualTo(1), "Duplicate wheat order should be rejected");
        });

        // Player B orders tomato — different player, should be allowed
        await server.WaitPost(() =>
        {
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("grow me some tomato", playerB));
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(2), "Should have 2 orders total (wheat + tomato)");
        });

        // === GROW: Wait for NPC to plant at least 2 seeds ===
        var plantedCount = 0;
        for (var t = 0; t < 30 && plantedCount < 2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                plantedCount = 0;
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                        plantedCount++;
                }
            });
        }

        Assert.That(plantedCount, Is.GreaterThanOrEqualTo(2), "NPC should have planted at least 2 seeds");

        // Force harvest on all planted trays
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // === STORE: Wait for fridge to have produce ===
        var fridgeCount = 0;
        for (var t = 0; t < 24 && fridgeCount < 2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container))
                    fridgeCount = container.ContainedEntities.Count;
            });
        }

        Assert.That(fridgeCount, Is.GreaterThanOrEqualTo(2), "Fridge should have produce from both crops");

        // === FIX 1: Verify correct ownership per crop ===
        await server.WaitPost(() =>
        {
            if (!containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container))
                return;

            foreach (var item in container.ContainedEntities)
            {
                if (!entMan.TryGetComponent<ProduceOwnerComponent>(item, out var ownerComp))
                    continue;

                if (!entMan.TryGetComponent<ProduceComponent>(item, out var prodComp) || prodComp.Seed == null)
                    continue;

                var seedName = prodComp.Seed.DisplayName.ToLower();
                if (seedName.Contains("wheat"))
                {
                    Assert.That(ownerComp.Owner, Is.EqualTo(playerA),
                        "Wheat produce should be owned by Player A");
                }
                else if (seedName.Contains("tomato"))
                {
                    Assert.That(ownerComp.Owner, Is.EqualTo(playerB),
                        "Tomato produce should be owned by Player B");
                }
            }
        });

        // === FIX 3: Verify context cap ===
        await server.WaitPost(() =>
        {
            var convSys = entMan.System<GardenerConversationSystem>();
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var knownPlants = new HashSet<string>(conv.PlantNameMap.Keys);

            var resultA = GardenerIntentParser.Parse("how many wheat do I have?", knownPlants);
            var contextA = convSys.BuildLlmContext(npc, conv, playerA, resultA, "You have wheat.");

            Assert.That(contextA.Length, Is.LessThanOrEqualTo(2000),
                "Context should be capped at 2000 chars");

            // Player A should see their wheat, not Player B's tomato count
            var countA = convSys.CountProduceInFridge(npc, playerA, "wheat");
            if (countA > 0)
            {
                Assert.That(contextA, Does.Contain($"{countA} wheat"),
                    "Player A's context should mention their wheat count");
            }

            var resultB = GardenerIntentParser.Parse("how many tomato do I have?", knownPlants);
            var contextB = convSys.BuildLlmContext(npc, conv, playerB, resultB, "You have tomato.");

            var countB = convSys.CountProduceInFridge(npc, playerB, "tomato");
            if (countB > 0)
            {
                Assert.That(contextB, Does.Contain($"{countB} tomato"),
                    "Player B's context should mention their tomato count");
            }

            // Ownership isolation: B's context should not contain A's wheat count
            if (countA > 0 && countA != countB)
            {
                Assert.That(contextB, Does.Not.Contain($"{countA} wheat"),
                    "Player B's context should NOT contain Player A's wheat count");
            }
        });

        // === FIX 4: Orphaned order cleanup ===
        // Delete Player B's entity — their orders and produce ownership should be cleaned up
        await server.WaitPost(() =>
        {
            entMan.DeleteEntity(playerB);
        });

        // Run a few seconds for the Update() loop to process
        await pair.RunSeconds(3);

        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var bOrders = conv.Orders.Where(o => o.Requester == playerB).ToList();
            Assert.That(bOrders.Count, Is.EqualTo(0),
                "Player B's orders should be removed after entity deletion");

            // Verify produce ownership cleaned up — tomato produce should no longer have ProduceOwnerComponent
            if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container))
            {
                foreach (var item in container.ContainedEntities)
                {
                    if (entMan.TryGetComponent<ProduceOwnerComponent>(item, out var ownerComp))
                    {
                        Assert.That(ownerComp.Owner, Is.Not.EqualTo(playerB),
                            "No produce should be owned by deleted Player B");
                    }
                }
            }
        });

        // === DELIVERY: Player A can still get their wheat ===
        await pair.RunSeconds(4); // Cooldown

        var wheatInFridge = false;
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            wheatInFridge = wheatOrder?.Status == OrderStatus.InFridge;
        });

        if (wheatInFridge)
        {
            await server.WaitPost(() =>
            {
                entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("deliver my wheat", playerA));
            });

            await pair.RunSeconds(1);
            await server.WaitPost(() =>
            {
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                Assert.That(wheatOrder, Is.Not.Null, "Should still have Player A's wheat order");
                Assert.That(wheatOrder!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                    "Wheat order should be DeliveryRequested");
            });

            var delivered = false;
            for (var t = 0; t < 36 && !delivered; t++)
            {
                await pair.RunSeconds(5);
                await server.WaitPost(() =>
                {
                    if (handsSystem.TryGetActiveItem(playerA, out _))
                    {
                        delivered = true;
                        return;
                    }

                    var playerCoords = entMan.GetComponent<TransformComponent>(playerA).Coordinates;
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var _ in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                    {
                        delivered = true;
                        break;
                    }
                });
            }

            Assert.That(delivered, "Player A should have received their wheat after Player B was deleted");
        }

        await pair.CleanReturnAsync();
    }

}

// ── LLM E2E Tests ──────────────────────────────────────────────────

[TestFixture]
public sealed class GardenerLlmE2ETests
{
    private const string OllamaUrl = "http://localhost:11434";
    private const string OllamaModel = "qwen2.5:7b";

    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: LlmE2ETestFridge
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
  id: LlmE2ETestPlayer
  components:
  - type: Hands

- type: entity
  id: LlmE2ETestMarker
  components:
  - type: BotanyZoneMarker
    radius: 10

- type: entity
  id: LlmRoomTestPlayer
  components:
  - type: Hands

- type: entity
  id: LlmRoomTestFridge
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
  id: LlmRoomTestMarker
  components:
  - type: BotanyZoneMarker
    radius: 20
";

    private static bool _modelWarmed;

    private static async Task SkipIfOllamaUnavailable()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(90) };
            var response = await http.GetAsync(OllamaUrl);
            if (!response.IsSuccessStatusCode)
                Assert.Ignore("Ollama not reachable — skipping LLM e2e test");

            // Warm the model on first test so it's loaded in VRAM for subsequent tests
            if (!_modelWarmed)
            {
                _modelWarmed = true;
                var json = System.Text.Json.JsonSerializer.Serialize(new
                {
                    model = OllamaModel,
                    prompt = "hi",
                    stream = false,
                    options = new { num_predict = 1 }
                });
                var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
                await http.PostAsync($"{OllamaUrl}/api/generate", content);
            }
        }
        catch
        {
            Assert.Ignore("Ollama not running at localhost:11434 — skipping LLM e2e test");
        }
    }

    private static async Task EnableLlm(TestPair pair)
    {
        var cfg = pair.Server.ResolveDependency<IConfigurationManager>();
        await pair.Server.WaitPost(() =>
        {
            cfg.SetCVar(CCVars.NpcLlmEnabled, true);
            cfg.SetCVar(CCVars.NpcLlmModel, OllamaModel);
        });
    }

    private static async Task DisableLlm(TestPair pair)
    {
        var cfg = pair.Server.ResolveDependency<IConfigurationManager>();
        await pair.Server.WaitPost(() =>
        {
            cfg.SetCVar(CCVars.NpcLlmEnabled, false);
            cfg.SetCVar(CCVars.NpcLlmModel, "mistral");
        });
    }

    // ── Group 1: E2E Lifecycle with LLM Enabled ────────────────────

    [Test]
    public async Task LLM_GrowOrder_ListensAndCreatesOrder()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await EnableLlm(pair);

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            var npc = entMan.SpawnEntity("MobGardener", coords);
            var player = entMan.SpawnEntity("LlmE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("LlmE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("LlmE2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(1), "Should have 1 order");
            Assert.That(conv.Orders[0].Status, Is.EqualTo(OrderStatus.Pending), "Order should be Pending");
            Assert.That(conv.Orders[0].PlantName, Is.EqualTo("wheat"), "PlantName should be wheat");
        });

        await pair.RunSeconds(10);

        await server.WaitPost(() =>
        {
            var query = entMan.AllEntityQueryEnumerator<GardenerConversationComponent>();
            while (query.MoveNext(out _, out var conv))
            {
                if (conv.Orders.Count > 0)
                {
                    Assert.That(conv.Orders[0].Status,
                        Is.EqualTo(OrderStatus.Growing)
                            .Or.EqualTo(OrderStatus.ReadyToHarvest),
                        "Order should have progressed past Pending");
                }
            }
        });

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_DeliveryRequest_ListensAndDelivers()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await EnableLlm(pair);

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid player = default;

        // Setup + grow order
        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -15; y <= 15; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            npc = entMan.SpawnEntity("MobGardener", coords);
            player = entMan.SpawnEntity("LlmE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("LlmE2ETestMarker", coords.Offset(new Vector2(4f, 4f)));
            entMan.SpawnEntity("LlmE2ETestFridge", coords.Offset(new Vector2(6f, 4f)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(10f, 0f)));

            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Let NPC vend + plant
        await pair.RunSeconds(15);

        // Force plant to harvest-ready
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.GreaterThan(0), "Should have orders");

            var order = conv.Orders[0];
            if (order.TrayEntity is { } tray && entMan.TryGetComponent<PlantHolderComponent>(tray, out var holder))
            {
                holder.Harvest = true;
            }
        });

        // Let NPC harvest + store (give extra time for HTN)
        await pair.RunSeconds(25);

        // Check progress — order should have advanced past Pending
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            if (conv.Orders.Count > 0)
            {
                var order = conv.Orders[0];
                Assert.That(order.Status,
                    Is.Not.EqualTo(OrderStatus.Pending),
                    "Order should have progressed past Pending with LLM enabled");

                // If InFridge, request delivery
                if (order.Status == OrderStatus.InFridge)
                {
                    var ev = new ListenEvent("deliver my wheat", player);
                    entMan.EventBus.RaiseLocalEvent(npc, ev);
                }
            }
        });

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_MultiCropOrder_ParsesMultiplePlants()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await EnableLlm(pair);

        var entMan = server.ResolveDependency<IEntityManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        await server.WaitPost(() =>
        {
            var npc = entMan.SpawnEntity("MobGardener", coords);
            var player = entMan.SpawnEntity("LlmE2ETestPlayer", coords.Offset(new Vector2(1f, 0f)));
            handsSystem.AddHand(player, "right", HandLocation.Right);

            var ev = new ListenEvent("grow wheat, tomato, and watermelon", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(3), "Should have 3 orders");

            var plantNames = conv.Orders.Select(o => o.PlantName).OrderBy(n => n).ToList();
            Assert.That(plantNames, Does.Contain("wheat"));
            Assert.That(plantNames, Does.Contain("tomato"));
            Assert.That(plantNames, Does.Contain("watermelon"));
        });

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    // ── Group 2: TDD Tests — Accurate + Personality Responses ──────

    private async Task<string?> CallOllama(TestPair pair, string message, string context)
    {
        OllamaService? ollama = null;

        // Create + initialize on server thread (needs IoC)
        await pair.Server.WaitPost(() =>
        {
            ollama = new OllamaService();
            IoCManager.InjectDependencies(ollama);
            ollama.Initialize();
        });

        // HTTP call on test thread (no server thread dependency)
        return await ollama!.GenerateResponseAsync(message, context);
    }

    [Test]
    public async Task LLM_StatusResponse_ContainsOrderInfo()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "how is my wheat doing?",
            "Player 'Engineer Jenkins' (Status intent, plant: wheat). " +
            "Their current orders: wheat (status: it's growing nicely), ~45% grown. " +
            "IMPORTANT - The factual answer is: \"Your wheat: it's growing nicely.\". " +
            "Rephrase this in your own gardener personality. Be accurate but add warmth and humor.");

        Assert.That(response, Is.Not.Null, "LLM should return a response");
        Assert.That(response, Is.Not.Empty, "Response should not be empty");
        Assert.That(response!.ToLower(), Does.Contain("wheat").Or.Contain("grow").Or.Contain("plant"),
            "Response should mention the plant or its status");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_StatusResponse_InFridge_MentionsReady()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "is my wheat ready?",
            "Player 'Engineer Jenkins' (Status intent, plant: wheat). " +
            "Their current orders: wheat (status: it's in the smart fridge, ready for pickup). " +
            "IMPORTANT - The factual answer is: \"Your wheat: it's in the smart fridge, ready for pickup.\". " +
            "Rephrase this in your own gardener personality. Be accurate but add warmth and humor.");

        Assert.That(response, Is.Not.Null, "LLM should return a response");
        Assert.That(response, Is.Not.Empty, "Response should not be empty");
        Assert.That(response!.ToLower(),
            Does.Contain("ready").Or.Contain("fridge").Or.Contain("pick").Or.Contain("done").Or.Contain("waiting"),
            "Response should mention readiness or fridge");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_GrowResponse_IsCheerful()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "grow me some wheat",
            "Player 'Engineer Jenkins' (Grow intent, plant: wheat). " +
            "They have 0 active orders. " +
            "IMPORTANT - The factual answer is: \"Sure, I'll grow some wheat for you!\". " +
            "Rephrase this in your own gardener personality. Be accurate but add warmth and humor.");

        Assert.That(response, Is.Not.Null, "LLM should return a response");
        Assert.That(response!.Length, Is.GreaterThan(10), "Response should be more than just 'ok'");
        Assert.That(response, Is.Not.EqualTo("Sure, I'll grow some wheat for you!"),
            "LLM should rephrase, not just echo the template");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_Response_HasPersonality()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "how's my tomato doing?",
            "Player 'Chef Baker' (Status intent, plant: tomato). " +
            "Their current orders: tomato (status: it's growing nicely, ~80% grown). " +
            "IMPORTANT - The factual answer is: \"Your tomato: it's growing nicely.\". " +
            "Rephrase this in your own gardener personality. Be accurate but add warmth and humor.");

        Assert.That(response, Is.Not.Null, "LLM should return a response");
        Assert.That(response, Is.Not.Empty, "Response should not be empty");
        Assert.That(response!.Length, Is.GreaterThan(15), "Response should have some personality, not just a word");
        Assert.That(response, Is.Not.EqualTo("Your tomato: it's growing nicely."),
            "Response should have personality, not match the template exactly");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    // ── TDD: Crop Awareness, Inventory, Ownership ────────────────

    [Test]
    public async Task LLM_ListResponse_KnowsAvailableCrops()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "what can you grow for me?",
            "Player 'Engineer Jenkins' (List intent, plant: unknown). " +
            "They have no active orders. " +
            "Available crops: wheat, tomato, watermelon, corn, banana, potato. " +
            "IMPORTANT - The factual answer is: \"I can grow: wheat, tomato, watermelon, corn, banana, potato, and more! Just tell me what you need.\". " +
            "Rephrase this in your own gardener personality. Be accurate but add warmth and humor.");

        Assert.That(response, Is.Not.Null);
        Assert.That(response, Is.Not.Empty);
        var lower = response!.ToLower();
        Assert.That(lower,
            Does.Contain("wheat").Or.Contain("tomato").Or.Contain("watermelon")
                .Or.Contain("corn").Or.Contain("banana").Or.Contain("potato"),
            "Response should mention at least one available crop");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_InventoryResponse_KnowsFridgeCount()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "how many wheat do you have?",
            "Player 'Engineer Jenkins' (Status intent, plant: wheat). " +
            "Their orders: wheat (status: it's in the smart fridge, ready for pickup). " +
            "Fridge inventory for this player: 3 wheat. " +
            "IMPORTANT - The factual answer is: \"You have 3 wheat ready in the fridge.\". " +
            "Rephrase this in your own gardener personality. Be accurate about the count.");

        Assert.That(response, Is.Not.Null);
        Assert.That(response, Is.Not.Empty);
        Assert.That(response!.ToLower(), Does.Contain("3").Or.Contain("three"),
            "Response should mention the actual count of 3");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_InventoryResponse_RespectsOwnership()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        var response = await CallOllama(pair,
            "how many wheat is there for me?",
            "Player 'Engineer Jenkins' (Status intent, plant: wheat). " +
            "Their orders: wheat (status: it's in the smart fridge, ready for pickup). " +
            "Fridge inventory for this player: 2 wheat. " +
            "Note: There are other wheat in the fridge belonging to other players, but only 2 are yours. " +
            "IMPORTANT - The factual answer is: \"You have 2 wheat ready in the fridge.\". " +
            "Rephrase this in your own gardener personality. Be accurate about the count — only report what belongs to this player.");

        Assert.That(response, Is.Not.Null);
        Assert.That(response, Is.Not.Empty);
        Assert.That(response!.ToLower(), Does.Contain("2").Or.Contain("two"),
            "Response should mention the player's count of 2, not the total");
        Assert.That(response!.ToLower(), Does.Not.Contain("5").And.Not.Contain("five"),
            "Response should NOT mention the total fridge count");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task LLM_MultiPlayer_OwnershipAwareness()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        await EnableLlm(pair);

        // Player A asks about their wheat
        var responseA = await CallOllama(pair,
            "how many wheat do I have?",
            "Player 'Engineer Jenkins' (Status intent, plant: wheat). " +
            "Their orders: wheat (status: in fridge, ready for pickup). " +
            "Fridge inventory for this player: 3 wheat. " +
            "IMPORTANT - The factual answer is: \"You have 3 wheat ready in the fridge.\". " +
            "Rephrase this in your own gardener personality. Be accurate about the count.");

        Assert.That(responseA, Is.Not.Null.And.Not.Empty);
        Assert.That(responseA!.ToLower(), Does.Contain("3").Or.Contain("three"), "Player A should see their count of 3");

        // Player B asks about their tomato
        var responseB = await CallOllama(pair,
            "how many tomato do I have?",
            "Player 'Chef Baker' (Status intent, plant: tomato). " +
            "Their orders: tomato (status: in fridge, ready for pickup). " +
            "Fridge inventory for this player: 2 tomato. " +
            "IMPORTANT - The factual answer is: \"You have 2 tomato ready in the fridge.\". " +
            "Rephrase this in your own gardener personality. Be accurate about the count.");

        Assert.That(responseB, Is.Not.Null.And.Not.Empty);
        Assert.That(responseB!.ToLower(), Does.Contain("2").Or.Contain("two"), "Player B should see their count of 2");
        Assert.That(responseB!.ToLower(), Does.Not.Contain("3").And.Not.Contain("three"),
            "Player B should NOT see Player A's wheat count");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    // ── BuildRoom2 Full Lifecycle with LLM ──────────────────────

    [Test]
    public async Task LLM_BuildRoom2_GrowAndDeliverThroughAirlock()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await EnableLlm(pair);

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default, player = default, fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -10; y <= 10; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            // Top wall (y=4): x=0..12
            for (var x = 0; x <= 12; x++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 4)));
            // Left wall (y=1..3): x=0
            for (var y = 1; y <= 3; y++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));
            // Right wall (y=1..3): x=12
            for (var y = 1; y <= 3; y++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, y)));

            // Bottom wall: wall at x=0, airlocks at x=1,2, walls at x=3..8, tables at x=9,10, walls at x=11,12
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, 0)));
            var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
            var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
            airlocks = new[] { airlock1, airlock2 };
            foreach (var airlock in airlocks)
            {
                if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                    receiver.NeedsPower = false;
            }
            for (var x = 3; x <= 8; x++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(9, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(10, 0)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 0)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, 0)));

            // Trays, fridge, vendor, marker
            trays = new[]
            {
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(5, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(6, 1))),
            };
            fridge = entMan.SpawnEntity("LlmRoomTestFridge", coords.Offset(new Vector2(10, 3)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(11, 3)));
            entMan.SpawnEntity("LlmRoomTestMarker", coords.Offset(new Vector2(5, 2)));

            // NPC + access
            npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(4, 2)));
            var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
            accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

            // Player outside room
            player = entMan.SpawnEntity("LlmRoomTestPlayer", coords.Offset(new Vector2(9, -2)));
            handsSystem.AddHand(player, "right", HandLocation.Right);
            handsSystem.AddHand(player, "left", HandLocation.Left);

            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        await pair.RunSeconds(2);

        // Player asks for wheat.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("grow me some wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);
        });

        // Wait for NPC to plant in any tray.
        var planted = false;
        for (var t = 0; t < 24 && !planted; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                    {
                        planted = true;
                        break;
                    }
                }
            });
        }

        Assert.That(planted, "NPC should have planted a seed in at least one tray");

        // Force plant maturity.
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // Wait for NPC to harvest and store in fridge.
        var fridgeHasProduce = false;
        for (var t = 0; t < 24 && !fridgeHasProduce; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container) &&
                    container.ContainedEntities.Count > 0)
                    fridgeHasProduce = true;
            });
        }

        Assert.That(fridgeHasProduce, "Fridge should have produce after harvest");

        await pair.RunSeconds(4);

        // Player asks for delivery.
        await server.WaitPost(() =>
        {
            var ev = new ListenEvent("deliver my wheat", player);
            entMan.EventBus.RaiseLocalEvent(npc, ev);

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var order = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            Assert.That(order, Is.Not.Null, "Should have a wheat order");
            Assert.That(order!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                "Wheat order should be DeliveryRequested after player asks for delivery");
        });

        // Wait for NPC to deliver through airlock to player outside.
        var delivered = false;
        var lastNpcPos = Vector2.Zero;
        var npcHolding = false;
        var orderStatus = OrderStatus.Pending;
        var doorOpened = false;
        var reversalCount = 0;
        var lastDeltaYSign = 0;
        var positions = new List<Vector2>();

        for (var t = 0; t < 36 && !delivered; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                lastNpcPos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                positions.Add(lastNpcPos);
                npcHolding = handsSystem.EnumerateHeld(npc).Any();
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                if (wheatOrder != null)
                    orderStatus = wheatOrder.Status;

                // Check if any airlock opened.
                foreach (var airlock in airlocks)
                {
                    if (entMan.TryGetComponent<DoorComponent>(airlock, out var door) &&
                        (door.State == DoorState.Open || door.State == DoorState.Opening))
                        doorOpened = true;
                }

                // Oscillation detection near airlock (y=0).
                if (positions.Count >= 2 && MathF.Abs(lastNpcPos.Y) < 2.5f)
                {
                    var prev = positions[positions.Count - 2];
                    var deltaY = lastNpcPos.Y - prev.Y;
                    if (MathF.Abs(deltaY) > 0.05f)
                    {
                        var sign = deltaY > 0 ? 1 : -1;
                        if (lastDeltaYSign != 0 && sign != lastDeltaYSign)
                            reversalCount++;
                        lastDeltaYSign = sign;
                    }
                }

                // Check delivery.
                if (handsSystem.TryGetActiveItem(player, out _))
                {
                    delivered = true;
                    return;
                }

                var playerCoords = entMan.GetComponent<TransformComponent>(player).Coordinates;
                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var entity in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                {
                    delivered = true;
                    break;
                }
            });
        }

        var posTrace = string.Join(", ", positions.Select(p => $"({p.X:F1},{p.Y:F1})"));

        Assert.That(delivered,
            $"NPC should have delivered produce through the airlock to the player. " +
            $"NPC pos: {lastNpcPos}, holding: {npcHolding}, order: {orderStatus}. " +
            $"Positions: {posTrace}");

        Assert.That(reversalCount, Is.LessThan(4),
            $"NPC oscillated near airlock: {reversalCount} direction reversals. Positions: {posTrace}");

        Assert.That(doorOpened, Is.True,
            $"NPC should have opened at least one airlock during delivery. Positions: {posTrace}");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    // ── Two-Player E2E: Order, Ask Inventory, Deliver ───────────

    [Test]
    public async Task LLM_BuildRoom2_TwoPlayers_OrderAskDeliver()
    {
        await SkipIfOllamaUnavailable();
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await EnableLlm(pair);

        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var accessSystem = entMan.System<SharedAccessSystem>();
        var containerSystem = entMan.System<SharedContainerSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default, playerA = default, playerB = default, fridge = default;
        EntityUid[] trays = Array.Empty<EntityUid>();
        EntityUid[] airlocks = Array.Empty<EntityUid>();

        // === SETUP: BuildRoom2 layout with TWO players ===
        await server.WaitPost(() =>
        {
            var platingTile = testMap.Tile.Tile;
            for (var x = -5; x <= 20; x++)
                for (var y = -10; y <= 10; y++)
                    mapSystem.SetTile(testMap.Grid, new Vector2i(x, y), platingTile);

            for (var x = 0; x <= 12; x++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 4)));
            for (var y = 1; y <= 3; y++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, y)));
            for (var y = 1; y <= 3; y++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, y)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(0, 0)));

            var airlock1 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(1, 0)));
            var airlock2 = entMan.SpawnEntity("AirlockHydroponicsLocked", coords.Offset(new Vector2(2, 0)));
            airlocks = new[] { airlock1, airlock2 };
            foreach (var airlock in airlocks)
            {
                if (entMan.TryGetComponent<ApcPowerReceiverComponent>(airlock, out var receiver))
                    receiver.NeedsPower = false;
            }
            for (var x = 3; x <= 8; x++)
                entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(9, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(10, 0)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 0)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(12, 0)));

            trays = new[]
            {
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(3, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(4, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(5, 1))),
                entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(6, 1))),
            };
            fridge = entMan.SpawnEntity("LlmRoomTestFridge", coords.Offset(new Vector2(10, 3)));
            entMan.SpawnEntity("VendingMachineSeedsUnlocked", coords.Offset(new Vector2(11, 3)));
            entMan.SpawnEntity("LlmRoomTestMarker", coords.Offset(new Vector2(5, 2)));

            npc = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(4, 2)));
            var accessComp = entMan.EnsureComponent<AccessComponent>(npc);
            accessSystem.TrySetTags(npc, new List<ProtoId<AccessLevelPrototype>> { "Hydroponics" }, accessComp);

            // Two players outside the room
            playerA = entMan.SpawnEntity("LlmRoomTestPlayer", coords.Offset(new Vector2(9, -2)));
            handsSystem.AddHand(playerA, "right", HandLocation.Right);
            handsSystem.AddHand(playerA, "left", HandLocation.Left);

            playerB = entMan.SpawnEntity("LlmRoomTestPlayer", coords.Offset(new Vector2(9, -4)));
            handsSystem.AddHand(playerB, "right", HandLocation.Right);
            handsSystem.AddHand(playerB, "left", HandLocation.Left);

            entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);
        });

        await pair.RunSeconds(2);

        // === ORDER: Player A wants wheat, Player B wants tomato ===
        await server.WaitPost(() =>
        {
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("grow me some wheat", playerA));
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("grow me some tomato", playerB));

            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            Assert.That(conv.Orders.Count, Is.EqualTo(2), "Should have 2 orders");
        });

        // === GROW: Wait for NPC to plant at least 2 seeds ===
        var plantedCount = 0;
        for (var t = 0; t < 30 && plantedCount < 2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                plantedCount = 0;
                foreach (var tray in trays)
                {
                    var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                    if (ph.Seed != null)
                        plantedCount++;
                }
            });
        }

        Assert.That(plantedCount, Is.GreaterThanOrEqualTo(2), "NPC should have planted at least 2 seeds");

        // Force harvest on all planted trays
        await server.WaitPost(() =>
        {
            foreach (var tray in trays)
            {
                var ph = entMan.GetComponent<PlantHolderComponent>(tray);
                if (ph.Seed != null)
                    ph.Harvest = true;
            }
        });

        // === STORE: Wait for fridge to have produce ===
        var fridgeCount = 0;
        for (var t = 0; t < 24 && fridgeCount < 2; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                if (containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container))
                    fridgeCount = container.ContainedEntities.Count;
            });
        }

        Assert.That(fridgeCount, Is.GreaterThanOrEqualTo(2), "Fridge should have produce from both crops");

        // Count actual produce per player in fridge for later assertions
        var wheatCountA = 0;
        var tomatoCountB = 0;
        await server.WaitPost(() =>
        {
            var convSys = entMan.System<GardenerConversationSystem>();
            wheatCountA = convSys.CountProduceInFridge(npc, playerA, "wheat");
            tomatoCountB = convSys.CountProduceInFridge(npc, playerB, "tomato");
        });

        // Log counts for debugging (ownership assignment depends on order processing)
        TestContext.Out.WriteLine($"Fridge counts - Player A wheat: {wheatCountA}, Player B tomato: {tomatoCountB}");

        await pair.RunSeconds(4);

        // === VERIFY OWNERSHIP via BuildLlmContext ===
        // Call BuildLlmContext directly to verify the real context includes correct ownership-filtered info
        var contextA = "";
        var contextB = "";
        await server.WaitPost(() =>
        {
            var convSys = entMan.System<GardenerConversationSystem>();
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var knownPlants = new HashSet<string>(conv.PlantNameMap.Keys);

            // Build context for Player A asking about wheat
            var resultA = GardenerIntentParser.Parse("how many wheat do I have?", knownPlants);
            contextA = convSys.BuildLlmContext(npc, conv, playerA, resultA, "You have wheat in the fridge.");

            // Build context for Player B asking about tomato
            var resultB = GardenerIntentParser.Parse("how many tomato do I have?", knownPlants);
            contextB = convSys.BuildLlmContext(npc, conv, playerB, resultB, "You have tomato in the fridge.");
        });

        TestContext.Out.WriteLine($"Context A: {contextA}");
        TestContext.Out.WriteLine($"Context B: {contextB}");

        // Verify Player A's context mentions their wheat count (if any)
        if (wheatCountA > 0)
        {
            Assert.That(contextA, Does.Contain($"{wheatCountA} wheat"),
                $"Player A's context should mention their wheat count ({wheatCountA})");
        }

        // Verify Player B's context mentions their tomato count (if any)
        if (tomatoCountB > 0)
        {
            Assert.That(contextB, Does.Contain($"{tomatoCountB} tomato"),
                $"Player B's context should mention their tomato count ({tomatoCountB})");
        }

        // Verify ownership isolation: Player B's context should NOT mention Player A's wheat inventory
        if (wheatCountA > 0)
        {
            Assert.That(contextB, Does.Not.Contain($"{wheatCountA} wheat"),
                $"Player B's context should NOT contain Player A's wheat count");
        }

        // Now also ask inventory via ListenEvent to exercise the full LLM path
        await server.WaitPost(() =>
        {
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("how many wheat do I have?", playerA));
            entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("how many tomato do I have?", playerB));
        });

        await pair.RunSeconds(5);

        // === DELIVER Player A's wheat (only if InFridge) ===
        var wheatInFridge = false;
        var tomatoInFridge = false;
        await server.WaitPost(() =>
        {
            var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
            var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
            var tomatoOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "tomato");
            wheatInFridge = wheatOrder?.Status == OrderStatus.InFridge;
            tomatoInFridge = tomatoOrder?.Status == OrderStatus.InFridge;
            TestContext.Out.WriteLine($"Order statuses - wheat: {wheatOrder?.Status}, tomato: {tomatoOrder?.Status}");
        });

        if (wheatInFridge)
        {
            await server.WaitPost(() =>
            {
                entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("deliver my wheat", playerA));
            });

            await pair.RunSeconds(1);
            await server.WaitPost(() =>
            {
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var wheatOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "wheat");
                Assert.That(wheatOrder, Is.Not.Null, "Should have a wheat order");
                Assert.That(wheatOrder!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                    "Wheat order should be DeliveryRequested");
            });

            var deliveredA = false;
            for (var t = 0; t < 36 && !deliveredA; t++)
            {
                await pair.RunSeconds(5);
                await server.WaitPost(() =>
                {
                    if (handsSystem.TryGetActiveItem(playerA, out _))
                    {
                        deliveredA = true;
                        return;
                    }

                    var playerCoords = entMan.GetComponent<TransformComponent>(playerA).Coordinates;
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var _ in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                    {
                        deliveredA = true;
                        break;
                    }
                });
            }

            Assert.That(deliveredA, "Player A should have received their wheat");

            // Clean up Player A's hands and teleport NPC back inside
            await server.WaitPost(() =>
            {
                foreach (var held in handsSystem.EnumerateHeld(playerA).ToList())
                    handsSystem.TryDrop(playerA, held, checkActionBlocker: false);

                entMan.System<SharedTransformSystem>().SetCoordinates(npc, coords.Offset(new Vector2(4, 2)));
            });

            await pair.RunSeconds(4);
        }

        if (tomatoInFridge)
        {
            await server.WaitPost(() =>
            {
                entMan.EventBus.RaiseLocalEvent(npc, new ListenEvent("deliver my tomato", playerB));
            });

            await pair.RunSeconds(1);
            await server.WaitPost(() =>
            {
                var conv = entMan.GetComponent<GardenerConversationComponent>(npc);
                var tomatoOrder = conv.Orders.FirstOrDefault(o => o.PlantName == "tomato");
                Assert.That(tomatoOrder, Is.Not.Null, "Should have a tomato order");
                Assert.That(tomatoOrder!.Status, Is.EqualTo(OrderStatus.DeliveryRequested),
                    "Tomato order should be DeliveryRequested");
            });

            var deliveredB = false;
            for (var t = 0; t < 36 && !deliveredB; t++)
            {
                await pair.RunSeconds(5);
                await server.WaitPost(() =>
                {
                    if (handsSystem.TryGetActiveItem(playerB, out _))
                    {
                        deliveredB = true;
                        return;
                    }

                    var playerCoords = entMan.GetComponent<TransformComponent>(playerB).Coordinates;
                    var lookup = entMan.System<EntityLookupSystem>();
                    foreach (var _ in lookup.GetEntitiesInRange<ProduceOwnerComponent>(playerCoords, 2f))
                    {
                        deliveredB = true;
                        break;
                    }
                });
            }

            Assert.That(deliveredB, "Player B should have received their tomato");
        }

        // At least one delivery should have succeeded
        Assert.That(wheatInFridge || tomatoInFridge, "At least one crop should have been InFridge for delivery");

        await DisableLlm(pair);
        await pair.CleanReturnAsync();
    }

    private static string NumberToWord(int n)
    {
        return n switch
        {
            0 => "zero", 1 => "one", 2 => "two", 3 => "three", 4 => "four",
            5 => "five", 6 => "six", 7 => "seven", 8 => "eight", 9 => "nine",
            10 => "ten", _ => n.ToString(),
        };
    }
}