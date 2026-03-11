using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Botany;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Kitchen;
using Content.Server.NPC;
using Content.Server.Power.Components;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.Components.SolutionManager;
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

public sealed partial class ChefE2ETests
{
    [TestFixture, NonParallelizable]
    public sealed class BoxStationFixture
    {
        private TestPair _pair = default!;
        private IEntityManager _entMan = default!;
        private EntityUid _chef;
        private EntityUid _gardener;

        // Captured at OneTimeSetUp for position reset.
        private EntityCoordinates _chefStartPos;
        private EntityCoordinates _gardenerStartPos;

        // Captured vendor inventory for full restocking between tests.
        private Dictionary<(EntityUid, string), uint> _originalVendorStock = new();

        // Entity UIDs that existed at map load — everything else gets deleted in reset.
        private HashSet<EntityUid> _originalEntities = new();

        // Captured blackboards for restoring prototype-defined values after reset.
        private NPCBlackboard _chefBlackboard = default!;
        private NPCBlackboard _gardenerBlackboard = default!;

        [OneTimeSetUp]
        public async Task LoadBoxMap()
        {
            _pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
            var server = _pair.Server;
            _entMan = server.EntMan;
            var ticker = _entMan.System<GameTicker>();
            var protoMan = server.ResolveDependency<IPrototypeManager>();

            SuppressContainerLog(server.ResolveDependency<ILogManager>());

            await server.WaitAssertion(() =>
            {
                var opts = DeserializationOptions.Default with { InitializeMaps = true };
                ticker.LoadGameMap(protoMan.Index<GameMapPrototype>("Box"), out _, opts);
            });

            await server.WaitAssertion(() =>
            {
                var chefQuery = _entMan.EntityQueryEnumerator<ChefConversationComponent>();
                while (chefQuery.MoveNext(out var uid, out _)) { _chef = uid; break; }

                var gardQuery = _entMan.EntityQueryEnumerator<GardenerConversationComponent>();
                while (gardQuery.MoveNext(out var uid, out _)) { _gardener = uid; break; }

                Assert.That(_chef, Is.Not.EqualTo(default(EntityUid)), "Chef NPC should be spawned from SpawnMobChef");
                Assert.That(_gardener, Is.Not.EqualTo(default(EntityUid)), "Gardener NPC should be spawned from SpawnMobGardener");

                var conv = _entMan.GetComponent<ChefConversationComponent>(_chef);
                conv.StartupDelay = 0;

                // Capture initial positions for reset.
                _chefStartPos = _entMan.GetComponent<TransformComponent>(_chef).Coordinates;
                _gardenerStartPos = _entMan.GetComponent<TransformComponent>(_gardener).Coordinates;

                // Capture prototype-defined blackboard values (VisionRadius, NavInteract, etc.).
                _chefBlackboard = _entMan.GetComponent<HTNComponent>(_chef).Blackboard.ShallowClone();
                _gardenerBlackboard = _entMan.GetComponent<HTNComponent>(_gardener).Blackboard.ShallowClone();

                // Capture ALL vending machine inventory amounts for full restocking.
                var vendQuery = _entMan.EntityQueryEnumerator<VendingMachineComponent>();
                while (vendQuery.MoveNext(out var vendUid, out var vendComp))
                {
                    foreach (var kvp in vendComp.Inventory)
                        _originalVendorStock[(vendUid, kvp.Key)] = kvp.Value.Amount;
                }

                // Capture all entity UIDs that exist at map load.
                var allQuery = _entMan.EntityQueryEnumerator<MetaDataComponent>();
                while (allQuery.MoveNext(out var uid, out _))
                    _originalEntities.Add(uid);
            });
        }

        [SetUp]
        public async Task ResetState()
        {
            await _pair.Server.WaitAssertion(() =>
            {
                var handsSystem = _entMan.System<SharedHandsSystem>();
                var transformSystem = _entMan.System<SharedTransformSystem>();
                var godmodeSystem = _entMan.System<SharedGodmodeSystem>();
                var accessSystem = _entMan.System<SharedAccessSystem>();
                var inventorySystem = _entMan.System<InventorySystem>();
                var storageSystem = _entMan.System<SharedStorageSystem>();

                // ── Chef NPC Reset ──

                // HTN state.
                var htn = _entMan.GetComponent<HTNComponent>(_chef);
                htn.PlanningToken?.Cancel();
                htn.PlanningToken = null;
                htn.PlanningJob = null;
                htn.Plan = null;
                htn.PlanAccumulator = 0f;
                htn.Blackboard.Clear();
                foreach (var kvp in _chefBlackboard)
                    htn.Blackboard.SetValue(kvp.Key, kvp.Value);

                // Conversation state.
                var conv = _entMan.GetComponent<ChefConversationComponent>(_chef);
                conv.CurrentTask = null;
                conv.PriorityQueue.Clear();
                conv.AutoRecipeIndex = 0;
                conv.GardenerConfirmed = false;
                conv.FirstPlanTime = null;
                conv.LastObservedStatus = null;
                conv.LastStatusChangeTime = TimeSpan.Zero;
                conv.PlayerCooldowns.Clear();
                conv.StartupDelay = 0;

                // Steering — remove so NPC re-registers when needed.
                if (_entMan.HasComponent<NPCSteeringComponent>(_chef))
                    _entMan.RemoveComponent<NPCSteeringComponent>(_chef);

                // Hands — return original items (backpack beakers) to backpack,
                // delete non-original items.
                foreach (var held in handsSystem.EnumerateHeld(_chef).ToList())
                {
                    handsSystem.TryDrop(_chef, held);
                    if (_originalEntities.Contains(held))
                    {
                        // Put it back in the backpack so it's findable next test.
                        if (inventorySystem.TryGetSlotEntity(_chef, "back", out var chefBackpack))
                            storageSystem.Insert(chefBackpack.Value, held, out _);
                    }
                    else
                    {
                        _entMan.DeleteEntity(held);
                    }
                }

                // Position — teleport back to start.
                transformSystem.SetCoordinates(_chef, _chefStartPos);

                // Godmode — disable if enabled.
                godmodeSystem.DisableGodmode(_chef);

                // Access — clear any granted access tags.
                if (_entMan.TryGetComponent<AccessComponent>(_chef, out var chefAccess))
                    accessSystem.TrySetTags(_chef, new List<ProtoId<AccessLevelPrototype>>(), chefAccess);

                // ── Gardener NPC Reset ──

                // HTN state.
                var gHtn = _entMan.GetComponent<HTNComponent>(_gardener);
                gHtn.PlanningToken?.Cancel();
                gHtn.PlanningToken = null;
                gHtn.PlanningJob = null;
                gHtn.Plan = null;
                gHtn.PlanAccumulator = 0f;
                gHtn.Blackboard.Clear();
                foreach (var kvp in _gardenerBlackboard)
                    gHtn.Blackboard.SetValue(kvp.Key, kvp.Value);

                // Conversation state.
                var gConv = _entMan.GetComponent<GardenerConversationComponent>(_gardener);
                gConv.Orders.Clear();
                gConv.PlayerCooldowns.Clear();
                gConv.TrayTendCooldowns.Clear();
                // DO NOT clear PlantNameMap or SeedPacketMap — built at startup.

                // Steering.
                if (_entMan.HasComponent<NPCSteeringComponent>(_gardener))
                    _entMan.RemoveComponent<NPCSteeringComponent>(_gardener);

                // Hands — same logic: return originals to backpack.
                foreach (var held in handsSystem.EnumerateHeld(_gardener).ToList())
                {
                    handsSystem.TryDrop(_gardener, held);
                    if (_originalEntities.Contains(held))
                    {
                        if (inventorySystem.TryGetSlotEntity(_gardener, "back", out var gardBackpack))
                            storageSystem.Insert(gardBackpack.Value, held, out _);
                    }
                    else
                    {
                        _entMan.DeleteEntity(held);
                    }
                }

                // Position.
                transformSystem.SetCoordinates(_gardener, _gardenerStartPos);

                // Godmode.
                godmodeSystem.DisableGodmode(_gardener);

                // Access.
                if (_entMan.TryGetComponent<AccessComponent>(_gardener, out var gAccess))
                    accessSystem.TrySetTags(_gardener, new List<ProtoId<AccessLevelPrototype>>(), gAccess);

                // ── World State Reset ──

                // Delete ALL entities that didn't exist at map load (spawned during tests).
                var toDelete = new List<EntityUid>();
                var metaQuery = _entMan.EntityQueryEnumerator<MetaDataComponent>();
                while (metaQuery.MoveNext(out var uid, out _))
                {
                    if (!_originalEntities.Contains(uid))
                        toDelete.Add(uid);
                }
                foreach (var uid in toDelete)
                {
                    if (_entMan.EntityExists(uid))
                        _entMan.DeleteEntity(uid);
                }

                // Restock ALL vending machine items to original amounts.
                var vendQuery = _entMan.EntityQueryEnumerator<VendingMachineComponent>();
                while (vendQuery.MoveNext(out var vendUid, out var vendComp))
                {
                    foreach (var kvp in vendComp.Inventory)
                    {
                        if (_originalVendorStock.TryGetValue((vendUid, kvp.Key), out var origAmount))
                            kvp.Value.Amount = origAmount;
                    }
                }

                // Clear SmartFridge contents.
                var containerSys = _entMan.System<SharedContainerSystem>();
                var fridgeQuery = _entMan.EntityQueryEnumerator<SmartFridgeComponent>();
                while (fridgeQuery.MoveNext(out var fridgeUid, out _))
                {
                    if (containerSys.TryGetContainer(fridgeUid, "smart_fridge_inventory", out var container))
                    {
                        foreach (var item in container.ContainedEntities.ToList())
                        {
                            containerSys.Remove(item, container);
                            if (_entMan.EntityExists(item))
                                _entMan.DeleteEntity(item);
                        }
                    }
                }

                // Reset plant holder weed levels.
                var holderQuery = _entMan.EntityQueryEnumerator<PlantHolderComponent>();
                while (holderQuery.MoveNext(out _, out var holder))
                {
                    holder.WeedLevel = 0;
                }

                // Clear solutions on beakers/containers in the chef's and gardener's
                // backpacks to prevent dirty reagents from causing stuck states.
                var solnSystem = _entMan.System<SharedSolutionContainerSystem>();
                foreach (var npc in new[] { _chef, _gardener })
                {
                    if (inventorySystem.TryGetSlotEntity(npc, "back", out var backpack)
                        && containerSys.TryGetContainer(backpack.Value, "storagebase", out var backpackContainer))
                    {
                        foreach (var item in backpackContainer.ContainedEntities)
                        {
                            foreach (var (_, solnEntity) in solnSystem.EnumerateSolutions((item, null)))
                            {
                                solnSystem.RemoveAllSolution(solnEntity);
                            }
                        }
                    }
                }
            });
        }

        [OneTimeTearDown]
        public async Task DisposeBoxMap()
        {
            await _pair.CleanReturnAsync();
        }

        /// <summary>
        /// Common setup for gardener chain tests: enable godmode, grant access,
        /// remove flour from vendors, delete loose flour entities.
        /// </summary>
        private async Task SetupGardenerChain()
        {
            await _pair.Server.WaitAssertion(() =>
            {
                var accessSystem = _entMan.System<SharedAccessSystem>();

                _entMan.System<SharedGodmodeSystem>().EnableGodmode(_chef);
                _entMan.System<SharedGodmodeSystem>().EnableGodmode(_gardener);

                GrantAccess(_entMan, accessSystem, _chef, "Kitchen", "Hydroponics");
                GrantAccess(_entMan, accessSystem, _gardener, "Hydroponics", "Kitchen");

                // Remove flour from every vending machine so chef must use the gardener chain.
                var vendQuery = _entMan.EntityQueryEnumerator<VendingMachineComponent>();
                while (vendQuery.MoveNext(out _, out var vendComp))
                {
                    if (vendComp.Inventory.TryGetValue("ReagentContainerFlour", out var flourEntry))
                        flourEntry.Amount = 0;
                }

                // Delete any loose ReagentContainerFlour entities already on the map.
                var toDelete = new List<EntityUid>();
                var metaQuery = _entMan.EntityQueryEnumerator<MetaDataComponent>();
                while (metaQuery.MoveNext(out var uid, out var meta))
                {
                    if (meta.EntityPrototype?.ID == "ReagentContainerFlour")
                        toDelete.Add(uid);
                }
                foreach (var uid in toDelete)
                    _entMan.DeleteEntity(uid);
            });
        }

        // ═══════════════════════════════════════════════════════════════════════
        // Observational tests (chef cooks autonomously, no gardener setup)
        // ═══════════════════════════════════════════════════════════════════════

        [Test, Explicit("Diagnostic only — run manually to observe chef for 8 minutes")]
        public async Task Chef_BoxStation_8MinObservation_Diagnostic()
        {
            var server = _pair.Server;
            var handsSystem = _entMan.System<SharedHandsSystem>();
            var log = "";

            // 240 ticks * 2s = 480s = 8 minutes
            for (var t = 0; t < 240; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    log += CollectBoxDebugTick(t, _entMan, handsSystem, _chef, _gardener);
                });
            }

            WriteBoxDebugLog("8MinObservation", log);
        }

        [Test]
        public async Task Chef_BoxStation_FullAutonomous_E2E()
        {
            const int targetFoodCount = 3;
            var (foodsOnTables, _, log) = await WaitForBoxFood(_pair, _entMan, _chef, _gardener, targetFoodCount);

            WriteBoxDebugLog("FullAutonomous", log);

            Assert.That(foodsOnTables.Count, Is.GreaterThanOrEqualTo(targetFoodCount),
                $"Chef should autonomously cook {targetFoodCount}+ different foods on Box station. " +
                $"Got {foodsOnTables.Count}: {string.Join(", ", foodsOnTables)}\nLog:\n{log}");

            Assert.That(_entMan.HasComponent<HTNComponent>(_chef), "Chef should still have HTN component");
            Assert.That(_entMan.HasComponent<HTNComponent>(_gardener), "Gardener should still have HTN component");
        }

        [Test]
        public async Task Chef_BoxStation_EvenFoodDistribution_E2E()
        {
            var server = _pair.Server;

            const int targetTotalFood = 8;
            var totalFood = 0;
            var log = "";
            var handsSystem = _entMan.System<SharedHandsSystem>();
            var foodPerTable = new Dictionary<EntityUid, int>();

            for (var t = 0; t < 150 && totalFood < targetTotalFood; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    log += CollectBoxDebugTick(t, _entMan, handsSystem, _chef, _gardener);

                    foodPerTable.Clear();
                    totalFood = 0;
                    var tableQuery = _entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                    var lookup = _entMan.System<EntityLookupSystem>();
                    while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
                    {
                        var count = 0;
                        foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
                        {
                            if (nearby == tableUid) continue;
                            if (!_entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                            var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
                            if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                                count++;
                        }
                        if (count > 0)
                            foodPerTable[tableUid] = count;
                        totalFood += count;
                    }
                });
            }

            WriteBoxDebugLog("EvenDistribution", log);

            Assert.That(totalFood, Is.GreaterThanOrEqualTo(targetTotalFood),
                $"Chef should cook {targetTotalFood}+ foods. Got {totalFood}.\nLog:\n{log}");

            Assert.That(foodPerTable.Count, Is.GreaterThanOrEqualTo(2),
                $"Food should be on 2+ tables, but only {foodPerTable.Count} table(s) have food. " +
                $"Distribution: {string.Join(", ", foodPerTable.Select(kv => $"{kv.Key}: {kv.Value}"))}\nLog:\n{log}");

            var maxOnOne = foodPerTable.Values.Max();
            Assert.That(maxOnOne, Is.LessThanOrEqualTo(totalFood / 2),
                $"No table should have >50% of food. Worst table has {maxOnOne}/{totalFood}. " +
                $"Distribution: {string.Join(", ", foodPerTable.Select(kv => $"{kv.Key}: {kv.Value}"))}\nLog:\n{log}");
        }

        [Test]
        public async Task Chef_BoxStation_RecipeCap_E2E()
        {
            var server = _pair.Server;

            var log = "";
            var handsSystem = _entMan.System<SharedHandsSystem>();
            var lookup = _entMan.System<EntityLookupSystem>();
            var foodCounts = new Dictionary<string, int>();

            for (var t = 0; t < 150; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    if (t % 10 == 0)
                    {
                        var pos = _entMan.GetComponent<TransformComponent>(_chef).Coordinates;
                        var conv = _entMan.GetComponent<ChefConversationComponent>(_chef);
                        var taskInfo = conv.CurrentTask != null
                            ? $"{conv.CurrentTask.RecipeName}({conv.CurrentTask.Status})"
                            : "none";
                        var heldItems = string.Join(",", handsSystem.EnumerateHeld(_chef)
                            .Select(h => _entMan.GetComponent<MetaDataComponent>(h).EntityPrototype?.ID ?? "?"));
                        log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskInfo} hands=[{heldItems}]\n";
                    }

                    foodCounts.Clear();
                    var tableQuery = _entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                    while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
                    {
                        foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
                        {
                            if (nearby == tableUid) continue;
                            if (!_entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                            var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
                            if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                            {
                                foodCounts.TryGetValue(meta.EntityPrototype.ID, out var c);
                                foodCounts[meta.EntityPrototype.ID] = c + 1;
                            }
                        }
                    }
                });
            }

            WriteBoxDebugLog("RecipeCap", log);

            foreach (var kvp in foodCounts)
            {
                Assert.That(kvp.Value, Is.LessThanOrEqualTo(5),
                    $"Food {kvp.Key} count ({kvp.Value}) exceeds cap of 5 on serving tables.\nAll counts: " +
                    $"{string.Join(", ", foodCounts.Select(k => $"{k.Key}={k.Value}"))}\nLog:\n{log}");
            }

            var totalFood = foodCounts.Values.Sum();
            Assert.That(totalFood, Is.GreaterThanOrEqualTo(1),
                $"Chef should have produced at least 1 food item.\nLog:\n{log}");
        }

        [Test]
        public async Task Chef_BoxStation_NeverStuck_3Min_E2E()
        {
            var server = _pair.Server;

            var log = "";
            var handsSystem = _entMan.System<SharedHandsSystem>();
            var lookup = _entMan.System<EntityLookupSystem>();

            var lastStatus = "";
            var lastPosX = 0f;
            var lastPosY = 0f;
            var sameStateTicks = 0;
            var maxSameStateTicks = 0;
            var nullPlanTicks = 0;
            var totalFoodProduced = 0;
            var stuckDetails = "";

            const int totalTicks = 90;
            const int tickSeconds = 2;
            const int stuckThresholdTicks = 75;

            for (var t = 0; t < totalTicks; t++)
            {
                await _pair.RunSeconds(tickSeconds);
                await server.WaitPost(() =>
                {
                    var pos = _entMan.GetComponent<TransformComponent>(_chef).Coordinates;
                    var conv = _entMan.GetComponent<ChefConversationComponent>(_chef);
                    var htn = _entMan.GetComponent<HTNComponent>(_chef);

                    var taskStatus = "none";
                    if (conv.CurrentTask != null)
                        taskStatus = $"{conv.CurrentTask.RecipeName}:{conv.CurrentTask.Status}";

                    var hasPlan = htn.Plan != null && htn.Plan.Tasks.Count > 0;
                    var planInfo = hasPlan ? $"plan={htn.Plan!.Tasks.Count}ops" : "NO_PLAN";

                    var heldItems = string.Join(",", handsSystem.EnumerateHeld(_chef)
                        .Select(h => _entMan.GetComponent<MetaDataComponent>(h).EntityPrototype?.ID ?? "?"));
                    if (string.IsNullOrEmpty(heldItems)) heldItems = "empty";

                    log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus} {planInfo} hands=[{heldItems}]\n";

                    var curX = pos.X;
                    var curY = pos.Y;
                    var posChanged = Math.Abs(curX - lastPosX) > 0.5f || Math.Abs(curY - lastPosY) > 0.5f;

                    if (taskStatus == lastStatus && !posChanged)
                    {
                        sameStateTicks++;
                        if (sameStateTicks > maxSameStateTicks)
                            maxSameStateTicks = sameStateTicks;
                        if (sameStateTicks >= stuckThresholdTicks)
                            stuckDetails += $"  STUCK at t={t}: status={taskStatus} pos=({curX:F1},{curY:F1}) for {sameStateTicks * tickSeconds}s\n";
                    }
                    else
                    {
                        lastStatus = taskStatus;
                        lastPosX = curX;
                        lastPosY = curY;
                        sameStateTicks = 0;
                    }

                    nullPlanTicks++;

                    var foodCount = 0;
                    var tableQuery = _entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                    while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
                    {
                        foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
                        {
                            if (nearby == tableUid) continue;
                            if (!_entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                            var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
                            if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                                foodCount++;
                        }
                    }
                    totalFoodProduced = foodCount;
                });
            }

            WriteBoxDebugLog("NeverStuck_3Min", log);

            Assert.That(maxSameStateTicks, Is.LessThan(stuckThresholdTicks),
                $"Chef was stuck on the same status+position for {maxSameStateTicks * tickSeconds}s (threshold: {stuckThresholdTicks * tickSeconds}s).\n" +
                $"Details:\n{stuckDetails}\nLog:\n{log}");

            Assert.That(totalFoodProduced, Is.GreaterThanOrEqualTo(1),
                $"Chef should have produced at least 1 food item in 3 minutes.\nLog:\n{log}");

            Assert.That(_entMan.HasComponent<HTNComponent>(_chef), "Chef should still have HTN component after 3 minutes");
        }

        // ═══════════════════════════════════════════════════════════════════════
        // Gardener chain tests (merged — 5 tests → 2)
        // ═══════════════════════════════════════════════════════════════════════

        /// <summary>
        /// Combined gardener chain E2E: runs the full wheat→flour→bread chain once,
        /// then verifies multiple outcomes in sequence:
        /// 1. Bread appears on serving table (GardenerChain)
        /// 2. SmartFridge has no ghost entries (SmartFridgeCleanup)
        /// 3. Chef resumes cooking non-bread food (ResumeAfterGardener)
        /// </summary>
        [Test]
        public async Task Chef_BoxStation_GardenerChain_BreadAndResume_E2E()
        {
            await SetupGardenerChain();

            var server = _pair.Server;
            var handsSystem = _entMan.System<SharedHandsSystem>();

            // Phase 1: Wait for bread on a serving table.
            var breadPlaced = false;
            var log = "";
            var t = 0;

            for (; t < 150 && !breadPlaced; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    log += CollectBoxDebugTick(t, _entMan, handsSystem, _chef, _gardener);
                    breadPlaced = CountFoodOnTables(_entMan, "FoodBreadPlain") > 0;
                });
            }

            Assert.That(breadPlaced, Is.True,
                $"Chef should detect missing flour, request wheat from gardener, grind into flour, " +
                $"and bake bread on Box station.\nLog:\n{log}");

            // Phase 2: Verify SmartFridge has no ghost "(0)" entries.
            await server.WaitAssertion(() =>
            {
                var fridgeQuery = _entMan.EntityQueryEnumerator<SmartFridgeComponent>();
                while (fridgeQuery.MoveNext(out var fridgeUid, out var fridgeComp))
                {
                    foreach (var entry in fridgeComp.Entries)
                    {
                        if (fridgeComp.ContainedEntries.TryGetValue(entry, out var items))
                        {
                            Assert.That(items.Count, Is.GreaterThan(0),
                                $"SmartFridge {fridgeUid} has ghost entry '{entry.Name}' with 0 items");
                        }
                        else
                        {
                            Assert.Fail($"SmartFridge {fridgeUid} has entry '{entry.Name}' with no ContainedEntries key");
                        }
                    }
                }
            });

            // Phase 3: Continue running — chef should resume cooking additional (non-bread) food.
            var additionalFood = false;

            for (; t < 300 && !additionalFood; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    log += CollectBoxDebugTick(t, _entMan, handsSystem, _chef, _gardener);

                    var tableQuery = _entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                    var lookup = _entMan.System<EntityLookupSystem>();
                    while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
                    {
                        foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
                        {
                            if (nearby == tableUid) continue;
                            var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
                            if (meta.EntityPrototype?.ID != null
                                && meta.EntityPrototype.ID.StartsWith("Food")
                                && meta.EntityPrototype.ID != "FoodBreadPlain")
                            {
                                additionalFood = true;
                            }
                        }
                    }
                });
            }

            WriteBoxDebugLog("GardenerChain_BreadAndResume", log);

            Assert.That(additionalFood, Is.True,
                $"Chef should resume cooking after gardener chain and place " +
                $"additional food (not just bread) on serving tables.\nLog:\n{log}");

            Assert.That(_entMan.HasComponent<HTNComponent>(_chef), "Chef should still have HTN component");
            Assert.That(_entMan.HasComponent<HTNComponent>(_gardener), "Gardener should still have HTN component");
        }

        /// <summary>
        /// Combined gardener chain E2E: waits for first bread, adds weeds to trays,
        /// then verifies the chef continues cooking flour-based foods despite weeds.
        /// Covers:
        /// 1. Chef uses gardener-sourced flour for multiple recipes (bread, bun, bagel)
        /// 2. Gardener prioritizes planting over weeding
        /// </summary>
        [Test]
        public async Task Chef_BoxStation_GardenerChain_CooksWithWeedPressure_E2E()
        {
            await SetupGardenerChain();

            var server = _pair.Server;
            var handsSystem = _entMan.System<SharedHandsSystem>();

            // Phase 1: Wait for first bread (gardener chain completed).
            var breadCount = 0;
            var log = "";
            var t = 0;

            for (; t < 150 && breadCount < 1; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    log += CollectBoxDebugTick(t, _entMan, handsSystem, _chef, _gardener);
                    breadCount = CountFoodOnTables(_entMan, "FoodBreadPlain");
                });
            }

            Assert.That(breadCount, Is.GreaterThanOrEqualTo(1),
                $"Phase 1 failed: Chef should complete gardener chain and bake bread.\nLog:\n{log}");

            // Phase 2: Add weeds to empty trays to create weeding pressure.
            await server.WaitPost(() =>
            {
                var holderQuery = _entMan.EntityQueryEnumerator<PlantHolderComponent>();
                var weedCount = 0;
                while (holderQuery.MoveNext(out _, out var holder))
                {
                    if (holder.Seed == null && weedCount < 8)
                    {
                        holder.WeedLevel = 10;
                        weedCount++;
                    }
                }
                log += $"  [PHASE 2] Set WeedLevel=10 on {weedCount} empty trays\n";
            });

            // Phase 3: Wait for chef to cook additional flour-based foods (bun, bagel, etc.)
            // despite weedy trays competing for gardener attention.
            var flourFoodCount = 0;
            var flourFoodTypes = new HashSet<string> { "FoodBreadPlain", "FoodBreadBun", "FoodBagel" };

            for (; t < 200 && flourFoodCount < 3; t++)
            {
                await _pair.RunSeconds(2);
                await server.WaitPost(() =>
                {
                    log += CollectBoxDebugTick(t, _entMan, handsSystem, _chef, _gardener);

                    flourFoodCount = 0;
                    var tableQuery = _entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                    var lookup = _entMan.System<EntityLookupSystem>();
                    while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
                    {
                        foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
                        {
                            if (nearby == tableUid) continue;
                            if (!_entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                            var meta = _entMan.GetComponent<MetaDataComponent>(nearby);
                            if (meta.EntityPrototype?.ID != null && flourFoodTypes.Contains(meta.EntityPrototype.ID))
                                flourFoodCount++;
                        }
                    }
                });
            }

            WriteBoxDebugLog("GardenerChain_CooksWithWeedPressure", log);

            Assert.That(flourFoodCount, Is.GreaterThanOrEqualTo(3),
                $"Phase 3 failed: Chef should cook 3+ flour-based foods from gardener wheat " +
                $"despite weedy trays. Got {flourFoodCount} flour foods.\nLog:\n{log}");
        }
    }
}
