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

public sealed partial class ChefE2ETests
{
    /// <summary>
    /// Set up a kitchen room with floor tiles and spawn the chef NPC with godmode.
    /// Returns the chef NPC entity.
    /// </summary>
    private static EntityUid SetupKitchen(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile)
    {
        // Large tile area for pathfinding.
        for (var x = -5; x <= 25; x++)
            for (var y = -15; y <= 15; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Kitchen zone marker.
        entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(10, 0)));

        // Chef NPC at origin.
        var npc = entMan.SpawnEntity("MobChef", coords);
        entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);

        // Zero startup delay so chef acts immediately in tests.
        if (entMan.TryGetComponent<ChefConversationComponent>(npc, out var conv))
            conv.StartupDelay = 0;

        return npc;
    }

    /// <summary>
    /// Counts food items with the given prototype ID on all serving tables.
    /// </summary>
    private static int CountFoodOnTables(IEntityManager entMan, string protoId)
    {
        var count = 0;
        var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
        var lookup = entMan.System<EntityLookupSystem>();
        while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
        {
            foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
            {
                if (nearby == tableUid) continue;
                if (!entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                if (meta.EntityPrototype?.ID == protoId)
                    count++;
            }
        }
        return count;
    }

    // ── Shared Helpers ───────────────────────────────────────────────────

    /// <summary>
    /// Spawns an entity and disables its power requirement.
    /// </summary>
    private static EntityUid SpawnUnpowered(IEntityManager entMan, string protoId, EntityCoordinates coords)
    {
        var uid = entMan.SpawnEntity(protoId, coords);
        if (entMan.TryGetComponent<ApcPowerReceiverComponent>(uid, out var receiver))
            receiver.NeedsPower = false;
        return uid;
    }

    /// <summary>
    /// Spawns a Table + ChefE2ETestServingTable at the given coordinates.
    /// </summary>
    private static void SpawnServingTable(IEntityManager entMan, EntityCoordinates coords)
    {
        entMan.SpawnEntity("Table", coords);
        entMan.SpawnEntity("ChefE2ETestServingTable", coords);
    }

    /// <summary>
    /// Suppress known container cleanup log spam during microwave tests.
    /// </summary>
    private static void SuppressContainerLog(ILogManager logMan)
    {
        logMan.GetSawmill("system.container").Level = LogLevel.Fatal;
    }

    /// <summary>
    /// Removes all beaker-like items from the chef's backpack.
    /// </summary>
    private static void ClearBeakersFromBackpack(IEntityManager entMan, EntityUid chef)
    {
        var inventorySystem = entMan.System<InventorySystem>();
        if (!inventorySystem.TryGetSlotEntity(chef, "back", out var backEntity))
            return;
        if (!entMan.TryGetComponent<StorageComponent>(backEntity.Value, out var storage))
            return;

        var toRemove = new List<EntityUid>();
        foreach (var item in storage.StoredItems)
        {
            var meta = entMan.GetComponent<MetaDataComponent>(item.Key);
            if (meta.EntityPrototype?.ID is "LargeBeaker" or "ChefWaterBeaker" or "Beaker")
                toRemove.Add(item.Key);
        }
        foreach (var uid in toRemove)
        {
            entMan.System<SharedContainerSystem>().TryRemoveFromContainer(uid);
            entMan.DeleteEntity(uid);
        }
    }

    /// <summary>
    /// Grants access tags to an entity.
    /// </summary>
    private static void GrantAccess(
        IEntityManager entMan,
        SharedAccessSystem accessSystem,
        EntityUid entity,
        params string[] tags)
    {
        var access = entMan.EnsureComponent<AccessComponent>(entity);
        accessSystem.TrySetTags(entity,
            tags.Select(t => new ProtoId<AccessLevelPrototype>(t)).ToList(), access);
    }

    private struct FullKitchenResult
    {
        public EntityUid Chef;
        public EntityUid Microwave;
        public EntityUid MixingBowl;
    }

    private struct CompactTwoRoomResult
    {
        public EntityUid Chef;
        public EntityUid Gardener;
        public EntityUid SmartFridge;
        public EntityUid Microwave;
        public EntityUid MixingBowl;
        public EntityUid[] Airlocks;
    }

    /// <summary>
    /// Builds a compact two-room layout: kitchen (left) + garden (right) connected by airlock.
    /// Includes: microwave, grinder, sink, ChefVend, serving tables, hydroponics trays, seed vendor.
    /// </summary>
    private static CompactTwoRoomResult BuildCompactTwoRoomLayout(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedAccessSystem accessSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile)
    {
        // Floor tiles
        for (var x = 6; x <= 16; x++)
            for (var y = 9; y <= 15; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        // Walls — top (y=15) and bottom (y=9)
        for (var x = 6; x <= 16; x++)
        {
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 15)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(x, 9)));
        }
        // Walls — left (x=6) and right (x=16)
        for (var y = 10; y <= 14; y++)
        {
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(6, y)));
            entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(16, y)));
        }
        // Walls — divider (x=11) at y=14, y=11, y=10
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 14)));
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 11)));
        entMan.SpawnEntity("WallSolid", coords.Offset(new Vector2(11, 10)));

        // === Kitchen (left side) ===
        var microwave = SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(7, 14)));
        SpawnUnpowered(entMan, "KitchenReagentGrinder", coords.Offset(new Vector2(8, 14)));
        entMan.SpawnEntity("Sink", coords.Offset(new Vector2(9, 14)));
        var bowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(10, 14)));

        entMan.SpawnEntity("ChefE2ETestMarker", coords.Offset(new Vector2(8, 13)));
        SpawnUnpowered(entMan, "VendingMachineChefvend", coords.Offset(new Vector2(7, 10)));
        SpawnServingTable(entMan, coords.Offset(new Vector2(8, 10)));
        SpawnServingTable(entMan, coords.Offset(new Vector2(9, 10)));

        var chef = entMan.SpawnEntity("MobChef", coords.Offset(new Vector2(8, 11)));
        entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);
        GrantAccess(entMan, accessSystem, chef, "Kitchen");

        // === SmartFridge + Airlock (divider) ===
        var smartFridge = entMan.SpawnEntity("ChefE2ETestSmartFridge", coords.Offset(new Vector2(11, 13)));
        var airlock = SpawnUnpowered(entMan, "AirlockKitchenLocked", coords.Offset(new Vector2(11, 12)));

        // === Garden (right side) ===
        entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(12, 14)));
        entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(13, 14)));
        entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(14, 14)));
        entMan.SpawnEntity("hydroponicsTray", coords.Offset(new Vector2(15, 14)));
        entMan.SpawnEntity("ChefE2ETestBotanyMarker", coords.Offset(new Vector2(13, 13)));
        SpawnUnpowered(entMan, "VendingMachineSeedsUnlocked", coords.Offset(new Vector2(15, 10)));

        var gardener = entMan.SpawnEntity("MobGardener", coords.Offset(new Vector2(13, 11)));
        entMan.System<SharedGodmodeSystem>().EnableGodmode(gardener);
        GrantAccess(entMan, accessSystem, gardener, "Hydroponics", "Kitchen");

        return new CompactTwoRoomResult
        {
            Chef = chef,
            Gardener = gardener,
            SmartFridge = smartFridge,
            Microwave = microwave,
            MixingBowl = bowl,
            Airlocks = new[] { airlock },
        };
    }

    /// <summary>
    /// Sets up a full kitchen: floor tiles, chef, ChefVend, microwave (unpowered),
    /// sink, empty mixing bowl, and serving table.
    /// </summary>
    private static FullKitchenResult SetupFullKitchen(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile)
    {
        var chef = SetupKitchen(entMan, mapSystem, grid, coords, platingTile);

        SpawnUnpowered(entMan, "VendingMachineChefvend", coords.Offset(new Vector2(8, 0)));
        var microwave = SpawnUnpowered(entMan, "KitchenMicrowave", coords.Offset(new Vector2(6, 0)));
        entMan.SpawnEntity("Sink", coords.Offset(new Vector2(4, 2)));
        var bowl = entMan.SpawnEntity("LargeBeaker", coords.Offset(new Vector2(3, 0)));
        SpawnServingTable(entMan, coords.Offset(new Vector2(4, -4)));

        return new FullKitchenResult { Chef = chef, Microwave = microwave, MixingBowl = bowl };
    }

    /// <summary>
    /// Spawns a test player with hands and sends a speech request to the chef.
    /// </summary>
    private static EntityUid SpawnPlayerAndRequest(
        IEntityManager entMan,
        SharedHandsSystem handsSystem,
        EntityCoordinates coords,
        EntityUid chef,
        string requestText)
    {
        var player = entMan.SpawnEntity("ChefE2ETestPlayer", coords);
        handsSystem.AddHand(player, "right", HandLocation.Right);
        var ev = new ListenEvent(requestText, player);
        entMan.EventBus.RaiseLocalEvent(chef, ev);
        return player;
    }

    /// <summary>
    /// Runs a monitoring loop waiting for a specific food entity to appear near a serving table.
    /// Logs chef position, task status, and HTN plan each tick.
    /// </summary>
    private static async Task<(bool Found, string Log)> WaitForFoodOnTable(
        Pair.TestPair pair,
        IEntityManager entMan,
        EntityUid chef,
        TestMapData testMap,
        string foodId,
        int maxTicks = 60)
    {
        var found = false;
        var log = "";

        for (var t = 0; t < maxTicks && !found; t++)
        {
            await pair.RunSeconds(1);
            await pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                {
                    var ct = conv.CurrentTask;
                    var sub = ct.SubRecipeComplete ? " sub=done" : "";
                    taskStatus = $"{ct.RecipeName}:{ct.Status}{sub}";
                }

                var planInfo = "no HTN";
                if (entMan.TryGetComponent<HTNComponent>(chef, out var htn))
                    planInfo = htn.Plan != null ? $"plan={htn.Plan.CurrentTask}" : "no plan";

                var handsSystem = entMan.System<SharedHandsSystem>();
                var heldItems = string.Join(",", handsSystem.EnumerateHeld(chef)
                    .Select(h => entMan.GetComponent<MetaDataComponent>(h).EntityPrototype?.ID ?? "?"));
                if (string.IsNullOrEmpty(heldItems)) heldItems = "empty";

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus} {planInfo} hands=[{heldItems}]\n";

                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var uid in lookup.GetEntitiesInRange(testMap.MapCoords.Offset(new Vector2(4, -4)), 1.5f))
                {
                    var protoId = entMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                    if (protoId == foodId || (foodId.EndsWith("*") && protoId != null && protoId.StartsWith(foodId.TrimEnd('*'))))
                    {
                        found = true;
                        break;
                    }
                }
            });
        }

        return (found, log);
    }

    /// <summary>
    /// Runs a monitoring loop waiting for multiple food entities to appear near a serving table.
    /// Returns when ALL specified foods are found (or timeout).
    /// </summary>
    private static async Task<(bool AllFound, string Log)> WaitForMultipleFoodsOnTable(
        Pair.TestPair pair,
        IEntityManager entMan,
        EntityUid chef,
        TestMapData testMap,
        string[] foodIds,
        int maxTicks = 200,
        float secondsPerTick = 2)
    {
        var found = new HashSet<string>();
        var log = "";

        for (var t = 0; t < maxTicks && found.Count < foodIds.Length; t++)
        {
            await pair.RunSeconds(secondsPerTick);
            await pair.Server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
                var taskStatus = "no task";
                if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv) && conv.CurrentTask != null)
                {
                    var ct = conv.CurrentTask;
                    var sub = ct.SubRecipeComplete ? " sub=done" : "";
                    var extra = ct.ExtraIngredients.Count(n => n.Retrieved);
                    taskStatus = $"{ct.RecipeName}:{ct.Status}{sub} extra={extra}/{ct.ExtraIngredients.Count}";
                }

                var pending = entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv2)
                    ? conv2.PriorityQueue.Count(o => o.Status == ChefOrderStatus.Pending)
                    : 0;

                var planInfo = "no HTN";
                if (entMan.TryGetComponent<HTNComponent>(chef, out var htn))
                    planInfo = htn.Plan != null ? $"plan={htn.Plan.CurrentTask}" : "no plan";

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) task={taskStatus} pending={pending} {planInfo}\n";

                var lookup = entMan.System<EntityLookupSystem>();
                foreach (var uid in lookup.GetEntitiesInRange(testMap.MapCoords.Offset(new Vector2(4, -4)), 2.0f))
                {
                    var protoId = entMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                    if (protoId != null)
                    {
                        foreach (var foodId in foodIds)
                        {
                            if (protoId == foodId)
                                found.Add(foodId);
                        }
                    }
                }
            });
        }

        return (found.Count >= foodIds.Length, log);
    }

    // ── Box Map Debug Logging ─────────────────────────────────────────────

    private static readonly string LogDir;

    static ChefE2ETests()
    {
        // Walk up from the assembly output dir to find the project root (contains Content.IntegrationTests.csproj).
        var dir = AppDomain.CurrentDomain.BaseDirectory;
        for (var i = 0; i < 10 && dir != null; i++)
        {
            if (File.Exists(Path.Combine(dir, "Content.IntegrationTests.csproj")))
            {
                LogDir = Path.Combine(dir, "Tests", "NPC", "Kitchen", "Logs");
                return;
            }
            dir = Path.GetDirectoryName(dir);
        }
        // Fallback: write to temp.
        LogDir = Path.Combine(Path.GetTempPath(), "ChefE2ELogs");
    }

    /// <summary>
    /// Collects a detailed debug snapshot of chef + gardener state for Box map tests.
    /// </summary>
    private static string CollectBoxDebugTick(
        int tick,
        IEntityManager entMan,
        SharedHandsSystem handsSystem,
        EntityUid chef,
        EntityUid gardener)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append($"[t={tick,4}] ");

        // ── Chef state ──
        var cPos = entMan.GetComponent<TransformComponent>(chef).Coordinates.Position;
        sb.Append($"CHEF ({cPos.X:F1},{cPos.Y:F1}) ");

        if (entMan.TryGetComponent<ChefConversationComponent>(chef, out var conv))
        {
            sb.Append($"autoIdx={conv.AutoRecipeIndex} ");
            if (conv.CurrentTask != null)
            {
                var ct = conv.CurrentTask;
                var sub = ct.SubRecipeComplete ? " sub=done" : "";
                var bowl = ct.MixingBowl != null ? $" bowl={ct.MixingBowl}" : " bowl=NULL";
                var vendStatus = string.Join(",", ct.VendingNeeds.Select(v => $"{v.ItemPrototype}:{(v.Vended ? "Y" : "N")}"));
                var reagStatus = string.Join(",", ct.ReagentNeeds.Select(r => $"{r.ReagentId}:{(r.Poured ? "Y" : "N")}"));
                var crop = ct.NeededCrop != null ? $" crop={ct.NeededCrop}" : "";
                sb.Append($"task={ct.RecipeName}:{ct.Status}{sub}{bowl}{crop} vend=[{vendStatus}] reag=[{reagStatus}]");
            }
            else
            {
                sb.Append("task=NONE");
            }
            sb.Append($" gardConfirm={conv.GardenerConfirmed}");
        }

        // Chef hand
        var chefHand = "empty";
        if (handsSystem.TryGetActiveItem(chef, out var heldItem))
        {
            var hMeta = entMan.GetComponent<MetaDataComponent>(heldItem.Value);
            chefHand = hMeta.EntityPrototype?.ID ?? "unknown";
        }
        sb.Append($" hand={chefHand}");

        // Chef HTN plan
        if (entMan.TryGetComponent<HTNComponent>(chef, out var cHtn) && cHtn.Plan != null)
        {
            var cOp = cHtn.Plan.CurrentOperator.GetType().Name;
            sb.Append($" htn={cOp} idx={cHtn.Plan.Index}/{cHtn.Plan.Tasks.Count}");
        }
        else
        {
            sb.Append(" htn=no_plan");
        }

        sb.Append(" | ");

        // ── Gardener state ──
        var gPos = entMan.GetComponent<TransformComponent>(gardener).Coordinates.Position;
        sb.Append($"GARD ({gPos.X:F1},{gPos.Y:F1}) ");

        if (entMan.TryGetComponent<GardenerConversationComponent>(gardener, out var gConv))
        {
            sb.Append($"orders={gConv.Orders.Count}");
            if (gConv.Orders.Count > 0)
            {
                var o = gConv.Orders[0];
                sb.Append($" [{o.PlantName} st={o.Status}]");
            }
        }

        // ── Food on tables ──
        var foods = new List<string>();
        var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
        var lookup = entMan.System<EntityLookupSystem>();
        while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
        {
            foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
            {
                if (nearby == tableUid) continue;
                if (!entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                    foods.Add(meta.EntityPrototype.ID);
            }
        }
        if (foods.Count > 0)
            sb.Append($" | TABLES: {string.Join(", ", foods)}");

        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>
    /// Writes the accumulated debug log to a file in the Logs directory.
    /// </summary>
    private static void WriteBoxDebugLog(string testName, string log)
    {
        Directory.CreateDirectory(LogDir);
        var fileName = $"{testName}_{DateTime.Now:yyyyMMdd_HHmmss}.log";
        var path = Path.Combine(LogDir, fileName);
        File.WriteAllText(path, log);
    }

    // ── SmartFridge Test Setup ─────────────────────────────────────────────

    /// <summary>
    /// Sets up tiles, a chef, a SmartFridge, and a WheatBushel owned by <paramref name="wheatOwner"/>
    /// inserted into the fridge. Returns (chef, fridge, wheat).
    /// </summary>
    private static (EntityUid Chef, EntityUid Fridge, EntityUid Wheat) SetupSmartFridgeTest(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        SharedContainerSystem containerSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile tile,
        EntityUid? overrideOwner = null)
    {
        for (var x = -2; x <= 5; x++)
            for (var y = -2; y <= 5; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), tile);

        var chef = entMan.SpawnEntity("MobChef", coords);
        entMan.System<SharedGodmodeSystem>().EnableGodmode(chef);

        var fridge = entMan.SpawnEntity("ChefE2ETestSmartFridge", coords.Offset(new Vector2(2, 0)));

        var wheat = entMan.SpawnEntity("WheatBushel", coords.Offset(new Vector2(3, 0)));
        var ownerComp = entMan.EnsureComponent<ProduceOwnerComponent>(wheat);
        ownerComp.Owner = overrideOwner ?? chef;

        containerSystem.TryGetContainer(fridge, "smart_fridge_inventory", out var container);
        containerSystem.Insert(wheat, container!);

        return (chef, fridge, wheat);
    }

    // ── Standard Test Setup ───────────────────────────────────────────────

    private struct TestSetup : IAsyncDisposable
    {
        public TestPair Pair;
        public IEntityManager EntMan;
        public SharedMapSystem MapSystem;
        public TestMapData TestMap;
        public EntityCoordinates Coords;
        public Entity<MapGridComponent> Grid;
        public Tile Tile;

        public ValueTask DisposeAsync() => Pair.CleanReturnAsync();
    }

    private static async Task<TestSetup> CreateTestSetup(bool dirty = true)
    {
        var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = dirty });
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        return new TestSetup
        {
            Pair = pair,
            EntMan = entMan,
            MapSystem = mapSystem,
            TestMap = testMap,
            Coords = testMap.GridCoords,
            Grid = testMap.Grid,
            Tile = testMap.Tile.Tile,
        };
    }

    // ── Box Map Setup Helpers ─────────────────────────────────────────────

    private struct BoxSetupResult
    {
        public TestPair Pair;
        public IEntityManager EntMan;
        public EntityUid Chef;
        public EntityUid Gardener;
    }

    /// <summary>
    /// Loads the real Box station map, finds the auto-spawned chef and gardener,
    /// and zeroes the chef's startup delay. Returns everything needed by Box E2E tests.
    /// Caller must <c>await using</c> the returned <see cref="BoxSetupResult.Pair"/>.
    /// </summary>
    private static async Task<BoxSetupResult> SetupBoxStation()
    {
        var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;
        var ticker = entMan.System<GameTicker>();
        var protoMan = server.ResolveDependency<IPrototypeManager>();

        SuppressContainerLog(server.ResolveDependency<ILogManager>());

        await server.WaitAssertion(() =>
        {
            var opts = DeserializationOptions.Default with { InitializeMaps = true };
            ticker.LoadGameMap(protoMan.Index<GameMapPrototype>("Box"), out _, opts);
        });

        EntityUid chef = default;
        EntityUid gardener = default;

        await server.WaitAssertion(() =>
        {
            var chefQuery = entMan.EntityQueryEnumerator<ChefConversationComponent>();
            while (chefQuery.MoveNext(out var uid, out _)) { chef = uid; break; }

            var gardQuery = entMan.EntityQueryEnumerator<GardenerConversationComponent>();
            while (gardQuery.MoveNext(out var uid, out _)) { gardener = uid; break; }

            Assert.That(chef, Is.Not.EqualTo(default(EntityUid)), "Chef NPC should be spawned from SpawnMobChef");
            Assert.That(gardener, Is.Not.EqualTo(default(EntityUid)), "Gardener NPC should be spawned from SpawnMobGardener");

            var conv = entMan.GetComponent<ChefConversationComponent>(chef);
            conv.StartupDelay = 0;

        });

        return new BoxSetupResult { Pair = pair, EntMan = entMan, Chef = chef, Gardener = gardener };
    }

    /// <summary>
    /// Runs a monitoring loop on a Box map waiting for food items to appear on serving tables.
    /// Returns the distinct food prototype IDs found, the total count of food items, and a debug log.
    /// </summary>
    private static async Task<(HashSet<string> Foods, int TotalCount, string Log)> WaitForBoxFood(
        TestPair pair,
        IEntityManager entMan,
        EntityUid chef,
        EntityUid gardener,
        int targetDistinctFoods,
        int maxTicks = 300)
    {
        var server = pair.Server;
        var handsSystem = entMan.System<SharedHandsSystem>();
        var foodsOnTables = new HashSet<string>();
        var totalCount = 0;
        var log = "";

        for (var t = 0; t < maxTicks && foodsOnTables.Count < targetDistinctFoods; t++)
        {
            await pair.RunSeconds(2);
            await server.WaitPost(() =>
            {
                log += CollectBoxDebugTick(t, entMan, handsSystem, chef, gardener);

                totalCount = 0;
                var tableQuery = entMan.EntityQueryEnumerator<ServingTableMarkerComponent, TransformComponent>();
                var lookup = entMan.System<EntityLookupSystem>();
                while (tableQuery.MoveNext(out var tableUid, out _, out var tableXform))
                {
                    foreach (var nearby in lookup.GetEntitiesInRange(tableXform.Coordinates, 0.5f, LookupFlags.Uncontained))
                    {
                        if (nearby == tableUid) continue;
                        if (!entMan.HasComponent<Content.Shared.Item.ItemComponent>(nearby)) continue;
                        var meta = entMan.GetComponent<MetaDataComponent>(nearby);
                        if (meta.EntityPrototype?.ID != null && meta.EntityPrototype.ID.StartsWith("Food"))
                        {
                            foodsOnTables.Add(meta.EntityPrototype.ID);
                            totalCount++;
                        }
                    }
                }
            });
        }

        return (foodsOnTables, totalCount, log);
    }
}
