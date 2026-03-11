using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Server.NPC;
using Content.Shared.Damage.Systems;
using Content.Shared.NPC;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using System.Numerics;
using Content.IntegrationTests.Pair;

namespace Content.IntegrationTests.Tests.NPC.Kitchen;

[TestFixture]
public sealed class ChefNavigationTests
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: ChefNavTestMarker
  components:
  - type: KitchenZoneMarker
    radius: 20

- type: entity
  id: ChefNavTestServingTable
  components:
  - type: ServingTableMarker
    maxItemsPerTable: 2
";

    /// <summary>
    /// Lay floor tiles and spawn the chef NPC with godmode at origin.
    /// </summary>
    private static EntityUid SetupChefRoom(
        IEntityManager entMan,
        SharedMapSystem mapSystem,
        Entity<MapGridComponent> grid,
        EntityCoordinates coords,
        Tile platingTile)
    {
        for (var x = -5; x <= 25; x++)
            for (var y = -15; y <= 15; y++)
                mapSystem.SetTile(grid, new Vector2i(x, y), platingTile);

        entMan.SpawnEntity("ChefNavTestMarker", coords.Offset(new Vector2(10, 0)));

        var npc = entMan.SpawnEntity("MobChef", coords);
        entMan.System<SharedGodmodeSystem>().EnableGodmode(npc);

        return npc;
    }

    /// <summary>
    /// Wait for NPC to reach within range of target.
    /// </summary>
    private static async Task<(bool reached, string log)> WaitForNpcNear(
        TestPair pair,
        EntityUid npc,
        Vector2 targetPos,
        float range = 2f,
        int maxIterations = 12,
        float secondsPerStep = 5f)
    {
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var reached = false;
        var log = "";

        for (var t = 0; t < maxIterations && !reached; t++)
        {
            await pair.RunSeconds(secondsPerStep);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var dist = Vector2.Distance(pos, targetPos);

                var planInfo = "no HTN";
                if (entMan.TryGetComponent<HTNComponent>(npc, out var htn))
                    planInfo = htn.Plan != null ? $"plan={htn.Plan.CurrentTask}" : "no plan";

                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) dist={dist:F1} {planInfo}\n";

                if (dist <= range)
                    reached = true;
            });
        }

        return (reached, log);
    }

    [Test]
    public async Task Chef_NavigatesToMicrowave()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;

        await server.WaitPost(() =>
        {
            npc = SetupChefRoom(entMan, mapSystem, testMap.Grid, coords, testMap.Tile.Tile);
            entMan.SpawnEntity("KitchenMicrowave", coords.Offset(new Vector2(10, 0)));
        });

        var (reached, log) = await WaitForNpcNear(pair, npc, new Vector2(10, 0));

        await server.WaitAssertion(() =>
        {
            Assert.That(reached, Is.True,
                $"Chef should navigate to microwave at (10,0).\nPosition log:\n{log}");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task Chef_NavigatesToDistantMicrowave()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        var peakClosest = float.MaxValue;

        await server.WaitPost(() =>
        {
            npc = SetupChefRoom(entMan, mapSystem, testMap.Grid, coords, testMap.Tile.Tile);
            // Microwave farther away at (12,0).
            entMan.SpawnEntity("KitchenMicrowave", coords.Offset(new Vector2(12, 0)));
        });

        // NPC steering can oscillate, so check if it ever gets close enough.
        var log = "";
        for (var t = 0; t < 12; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var dist = Vector2.Distance(pos, new Vector2(12, 0));
                if (dist < peakClosest)
                    peakClosest = dist;
                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) dist={dist:F1}\n";
            });
        }

        // NPC should have gotten within 5 tiles at least once (proves it knows where to go).
        Assert.That(peakClosest, Is.LessThan(5f),
            $"Chef should approach microwave at (12,0). Closest: {peakClosest:F1}\nPosition log:\n{log}");

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task Chef_NavigatesToOffAxisMicrowave()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        var peakClosest = float.MaxValue;

        await server.WaitPost(() =>
        {
            npc = SetupChefRoom(entMan, mapSystem, testMap.Grid, coords, testMap.Tile.Tile);
            // Microwave off to the side at (8,6).
            entMan.SpawnEntity("KitchenMicrowave", coords.Offset(new Vector2(8, 6)));
        });

        var log = "";
        for (var t = 0; t < 12; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var dist = Vector2.Distance(pos, new Vector2(8, 6));
                if (dist < peakClosest)
                    peakClosest = dist;
                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) dist={dist:F1}\n";
            });
        }

        Assert.That(peakClosest, Is.LessThan(5f),
            $"Chef should approach off-axis microwave at (8,6). Closest: {peakClosest:F1}\nPosition log:\n{log}");

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task Chef_SpawnsWithRequiredComponents()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        EntityUid marker = default;

        await server.WaitPost(() =>
        {
            npc = SetupChefRoom(entMan, mapSystem, testMap.Grid, coords, testMap.Tile.Tile);
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(4, -4)));
            marker = entMan.SpawnEntity("ChefNavTestServingTable", coords.Offset(new Vector2(4, -4)));
        });

        await pair.RunSeconds(2);

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.HasComponent<HTNComponent>(npc), "NPC should have HTN");
            Assert.That(entMan.HasComponent<ActiveNPCComponent>(npc), "NPC should be active");
            Assert.That(entMan.HasComponent<ChefConversationComponent>(npc), "NPC should have ChefConversation");
            Assert.That(entMan.HasComponent<ServingTableMarkerComponent>(marker),
                "Marker should have ServingTableMarker");
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task Chef_NavigatesKitchenCircuit()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        var peakClosest = float.MaxValue;

        await server.WaitPost(() =>
        {
            npc = SetupChefRoom(entMan, mapSystem, testMap.Grid, coords, testMap.Tile.Tile);
            entMan.SpawnEntity("KitchenMicrowave", coords.Offset(new Vector2(10, 0)));
            entMan.SpawnEntity("Table", coords.Offset(new Vector2(4, -4)));
            entMan.SpawnEntity("ChefNavTestServingTable", coords.Offset(new Vector2(4, -4)));
        });

        var log = "";
        for (var t = 0; t < 12; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var dist = Vector2.Distance(pos, new Vector2(10, 0));
                if (dist < peakClosest)
                    peakClosest = dist;
                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) dist={dist:F1}\n";
            });
        }

        Assert.That(peakClosest, Is.LessThan(5f),
            $"Chef should approach microwave in kitchen layout. Closest: {peakClosest:F1}\n{log}");

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task Chef_NavigatesAroundCounters()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IEntityManager>();
        var mapSystem = entMan.System<SharedMapSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        EntityUid npc = default;
        var peakClosest = float.MaxValue;

        await server.WaitPost(() =>
        {
            npc = SetupChefRoom(entMan, mapSystem, testMap.Grid, coords, testMap.Tile.Tile);

            // L-shaped counter obstacle between NPC (0,0) and microwave (8,6).
            for (var y = 0; y <= 4; y++)
                entMan.SpawnEntity("TableCounterMetal", coords.Offset(new Vector2(4, y)));
            for (var x = 5; x <= 6; x++)
                entMan.SpawnEntity("TableCounterMetal", coords.Offset(new Vector2(x, 4)));

            entMan.SpawnEntity("KitchenMicrowave", coords.Offset(new Vector2(8, 6)));
        });

        var log = "";
        for (var t = 0; t < 12; t++)
        {
            await pair.RunSeconds(5);
            await server.WaitPost(() =>
            {
                var pos = entMan.GetComponent<TransformComponent>(npc).Coordinates.Position;
                var dist = Vector2.Distance(pos, new Vector2(8, 6));
                if (dist < peakClosest)
                    peakClosest = dist;
                log += $"  t={t}: pos=({pos.X:F1},{pos.Y:F1}) dist={dist:F1}\n";
            });
        }

        Assert.That(peakClosest, Is.LessThan(5f),
            $"Chef should approach microwave around counters. Closest: {peakClosest:F1}\n{log}");

        await pair.CleanReturnAsync();
    }
}
