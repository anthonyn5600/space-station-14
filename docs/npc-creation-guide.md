# SS14 NPC Creation Guide

A comprehensive guide to creating HTN-based NPCs in Space Station 14, based on the Gardener NPC implementation.

---

## Table of Contents

1. [Architecture Overview](#1-architecture-overview)
2. [Core Concepts](#2-core-concepts)
3. [Step-by-Step: Creating an NPC](#3-step-by-step-creating-an-npc)
4. [Key Lessons and Gotchas](#4-key-lessons-and-gotchas)
5. [Testing Patterns](#5-testing-patterns)
6. [Complete File Reference](#6-complete-file-reference)

---

## 1. Architecture Overview

SS14 NPCs use a **Hierarchical Task Network (HTN)** system. The NPC continuously plans and executes tasks by evaluating a tree of prioritized behaviors.

### How It Works

```
HTN Planning Loop:
1. Evaluate compound task (root) → try branches in priority order
2. For each branch → check preconditions, run operator Plan() methods
3. First valid branch becomes the plan → flattened list of primitive tasks
4. Execute primitives sequentially: Startup → Update (each frame) → Shutdown
5. When plan finishes or fails → re-plan
```

### Key Abstractions

| Concept | What it does | Defined in |
|---------|-------------|------------|
| **Compound Task** | Groups branches (selector: first valid branch wins) | YAML `htnCompound` prototype |
| **Branch** | Sequence of tasks (all must succeed) | YAML `branches:` list |
| **Primitive Task** | Single action with operator + preconditions | YAML `HTNPrimitiveTask` |
| **Operator** | Executes the actual logic (move, interact, etc.) | C# class extending `HTNOperator` |
| **Precondition** | Boolean gate checked before task runs | C# class extending `HTNPrecondition` |
| **Utility Query** | Finds and scores nearby target entities | YAML `utilityQuery` prototype |
| **Consideration** | Scores a single aspect of a target (distance, state) | C# class extending `UtilityConsideration` |
| **Blackboard** | Shared key-value state between all operators | `NPCBlackboard` dictionary |

### Data Flow

```
UtilityOperator          MoveToOperator         InteractWithOperator
     |                        |                        |
     | sets Target +          | reads                  | reads
     | TargetCoordinates      | TargetCoordinates      | Target
     |                        |                        |
     v                        v                        v
  [Blackboard] ---------> [Blackboard] ----------> [Blackboard]
```

---

## 2. Core Concepts

### 2.1 The NPCBlackboard

The blackboard is a shared dictionary that operators read from and write to. It flows data between tasks.

**Key constants** (`Content.Server/NPC/NPCBlackboard.cs`):

| Key | Type | Set by | Used by |
|-----|------|--------|---------|
| `Owner` | `EntityUid` | System | All operators |
| `OwnerCoordinates` | `EntityCoordinates` | System | Planning |
| `Target` | `EntityUid` | `UtilityOperator` | `InteractWithOperator` |
| `TargetCoordinates` | `EntityCoordinates` | `UtilityOperator` | `MoveToOperator` |
| `ActiveHand` | `string` | System | Preconditions |

**Default range values:**

| Key | Value | Used for |
|-----|-------|----------|
| `InteractRange` | 1.5f | Interaction distance |
| `MeleeRange` | 1.0f | Close-range actions |
| `VisionRadius` | 10f | Target search radius |
| `IdleRange` | 7f | Wander distance |

### 2.2 HTN Behavior Tree (YAML)

The behavior tree is defined as YAML prototypes. A **compound** task acts as a selector (tries branches in order). A **branch** is a sequence (all tasks must succeed).

```yaml
# Compound = selector: tries branches top-to-bottom, first valid wins
- type: htnCompound
  id: MyNPCCompound
  branches:
    - tasks:                              # Branch 1 (highest priority)
        - !type:HTNCompoundTask
          task: HighPriorityBehavior
    - tasks:                              # Branch 2
        - !type:HTNCompoundTask
          task: LowPriorityBehavior
    - tasks:                              # Branch 3 (fallback)
        - !type:HTNCompoundTask
          task: IdleCompound

# Each behavior is itself a compound with a single branch (sequence of primitives)
- type: htnCompound
  id: HighPriorityBehavior
  branches:
    - tasks:                              # Sequence: all must succeed
        - !type:HTNPrimitiveTask           # 1. Find target
          operator: !type:UtilityOperator
            proto: NearbyTargetQuery

        - !type:HTNPrimitiveTask           # 2. Prepare (get tool, etc.)
          operator: !type:SomeOperator

        - !type:HTNPrimitiveTask           # 3. Move to target
          operator: !type:MoveToOperator
            pathfindInPlanning: true
            removeKeyOnFinish: false
            targetKey: TargetCoordinates
            pathfindKey: TargetPathfind
            rangeKey: MeleeRange

        - !type:HTNPrimitiveTask           # 4. Interact with target
          preconditions:
            - !type:TargetInRangePrecondition
              targetKey: Target
              rangeKey: InteractRange
          operator: !type:InteractWithOperator
            targetKey: Target
```

**The standard pattern for most NPC behaviors:**
1. **Find** — `UtilityOperator` with a query (sets `Target` + `TargetCoordinates`)
2. **Prepare** — Custom operator (get tool, stow item, etc.)
3. **Move** — `MoveToOperator` (pathfinds to `TargetCoordinates`)
4. **Act** — `InteractWithOperator` (interacts with `Target`)

### 2.3 Operators

Operators are C# classes that perform the actual NPC actions.

**Base class** (`Content.Server/NPC/HTN/PrimitiveTasks/HTNOperator.cs`):

```csharp
public abstract partial class HTNOperator
{
    // One-time setup. Resolve entity systems here.
    public virtual void Initialize(IEntitySystemManager sysManager);

    // Called during planning. Return effects (blackboard changes) if valid.
    public virtual async Task<(bool Valid, Dictionary<string, object>? Effects)>
        Plan(NPCBlackboard blackboard, CancellationToken cancelToken);

    // Called every frame during execution. Return status.
    public virtual HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime);

    // Called when task starts executing.
    public virtual void Startup(NPCBlackboard blackboard);

    // Called when task ends (success or failure).
    public virtual void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status);
}
```

**Status values:**
- `Finished` — Task completed successfully, move to next task
- `Failed` — Task failed, abandon plan and re-plan
- `Continuing` — Still working, call `Update()` again next frame
- `BetterPlan` — Found something better, re-plan

**Built-in operators you'll use frequently:**

| Operator | Purpose | Key DataFields |
|----------|---------|---------------|
| `UtilityOperator` | Find best target via query | `proto` (query ID) |
| `MoveToOperator` | Pathfind and walk to target | `targetKey`, `rangeKey`, `pathfindInPlanning` |
| `InteractWithOperator` | Use item on / interact with target | `targetKey` |
| `WaitOperator` | Pause for a duration | `key` (blackboard key for duration) |

### 2.4 Preconditions

Preconditions are boolean checks that gate whether a task can run.

**Base class** (`Content.Server/NPC/HTN/Preconditions/HTNPrecondition.cs`):

```csharp
public abstract partial class HTNPrecondition
{
    public virtual void Initialize(IEntitySystemManager sysManager)
    {
        IoCManager.InjectDependencies(this);  // Injects [Dependency] fields
    }

    public abstract bool IsMet(NPCBlackboard blackboard);
}
```

**Useful built-in preconditions:**
- `TargetInRangePrecondition` — Is target within range? (has `Invert` field)
- `ActiveHandComponentPrecondition` — Does held item have specific components?
- `KeyExistsPrecondition` — Does a blackboard key exist?
- `ActiveHandFreePrecondition` — Is the hand empty?

### 2.5 Utility Queries and Considerations

Utility queries find and rank nearby entities. They combine a **query** (what to search for) with **considerations** (how to score results).

```yaml
- type: utilityQuery
  id: NearbyDryTrays
  query:
    - !type:ComponentQuery            # Find entities with PlantHolder component
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetNeedsWaterCon       # Custom: is water level low?
      threshold: 70
      curve: !type:BoolCurve          # Pass/fail (1.0 or 0.0)
    - !type:TargetDistanceCon         # Built-in: prefer closer targets
      curve: !type:PresetCurve
        preset: TargetDistance
    - !type:TargetAccessibleCon       # Built-in: can NPC reach it?
      curve: !type:BoolCurve
```

**How scoring works:** Each consideration outputs a score (0-1). All scores are **multiplied** together. The entity with the highest final score wins.

**Custom consideration pattern:**

```csharp
// Just declare the class with DataFields for thresholds.
// The actual scoring logic is in a system that handles the consideration.
public sealed partial class TargetNeedsWaterCon : UtilityConsideration
{
    [DataField]
    public float Threshold = 70f;
}
```

---

## 3. Step-by-Step: Creating an NPC

Using the Gardener NPC as a worked example.

### Step 1: Define Utility Queries

First, decide what targets your NPC needs to find. Create considerations for scoring them.

**Create consideration classes** in `Content.Server/NPC/Queries/Considerations/`:

```csharp
namespace Content.Server.NPC.Queries.Considerations;

/// <summary>
/// Returns 1f if the target plant holder has a seed and its water level
/// is at or below the threshold.
/// </summary>
public sealed partial class TargetNeedsWaterCon : UtilityConsideration
{
    [DataField]
    public float Threshold = 70f;
}
```

**Define query prototypes** in `Resources/Prototypes/NPCs/<your_npc>/utility_queries.yml`:

```yaml
- type: utilityQuery
  id: NearbyDryTrays
  query:
    - !type:ComponentQuery
      components:
        - type: PlantHolder
  considerations:
    - !type:TargetNeedsWaterCon
      threshold: 70
      curve: !type:BoolCurve
    - !type:TargetDistanceCon
      curve: !type:PresetCurve
        preset: TargetDistance
    - !type:TargetAccessibleCon
      curve: !type:BoolCurve
```

### Step 2: Create Custom Operators

For actions that don't exist in built-in operators, create custom ones.

**Template for a custom operator:**

```csharp
using Content.Shared.Hands.EntitySystems;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators.MyNpc;

public sealed partial class MyCustomOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;

    // Configurable from YAML via DataField
    [DataField]
    public string SomeParameter = "default";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);  // Required: injects [Dependency] fields
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        // Your logic here...

        return HTNOperatorStatus.Finished;  // or Failed, Continuing
    }

    public override void TaskShutdown(NPCBlackboard blackboard, HTNOperatorStatus status)
    {
        base.TaskShutdown(blackboard, status);
        // Clean up blackboard keys if needed
        blackboard.Remove<EntityUid>("SomeKey");
    }
}
```

**Real example — PickUpToolOperator** (gets tools from backpack by tag):

```csharp
public sealed partial class PickUpToolOperator : HTNOperator
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    private SharedHandsSystem _handsSystem = default!;
    private InventorySystem _inventorySystem = default!;
    private SharedStorageSystem _storageSystem = default!;
    private TagSystem _tagSystem = default!;

    [DataField]
    public string Tag = string.Empty;    // "Bucket", "Hoe", etc.

    [DataField]
    public bool Stow;                    // true = put hand item in backpack

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _handsSystem = sysManager.GetEntitySystem<SharedHandsSystem>();
        _inventorySystem = sysManager.GetEntitySystem<InventorySystem>();
        _storageSystem = sysManager.GetEntitySystem<SharedStorageSystem>();
        _tagSystem = sysManager.GetEntitySystem<TagSystem>();
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_inventorySystem.TryGetSlotEntity(owner, "back", out var backpack) ||
            !_entMan.TryGetComponent<StorageComponent>(backpack, out var storageComp))
            return HTNOperatorStatus.Failed;

        return Stow
            ? StowItem(owner, backpack.Value, storageComp)
            : GetTool(owner, backpack.Value, storageComp);
    }

    private HTNOperatorStatus GetTool(EntityUid owner, EntityUid backpack,
        StorageComponent storageComp)
    {
        // Already holding the right tool?
        if (_handsSystem.TryGetActiveItem(owner, out var activeItem) &&
            _tagSystem.HasTag(activeItem.Value, Tag))
            return HTNOperatorStatus.Finished;

        // Stow current item first
        if (activeItem != null)
        {
            if (!_storageSystem.Insert(backpack, activeItem.Value, out _,
                owner, storageComp, playSound: false))
                return HTNOperatorStatus.Failed;
        }

        // Find item with matching tag in backpack
        foreach (var item in storageComp.Container.ContainedEntities)
        {
            if (_tagSystem.HasTag(item, Tag))
            {
                if (_handsSystem.TryPickupAnyHand(owner, item,
                    checkActionBlocker: false, animate: false))
                    return HTNOperatorStatus.Finished;
            }
        }

        return HTNOperatorStatus.Failed;
    }

    private HTNOperatorStatus StowItem(EntityUid owner, EntityUid backpack,
        StorageComponent storageComp)
    {
        if (!_handsSystem.TryGetActiveItem(owner, out var activeItem))
            return HTNOperatorStatus.Finished;  // Hand already empty

        if (!_storageSystem.Insert(backpack, activeItem.Value, out _,
            owner, storageComp, playSound: false))
            return HTNOperatorStatus.Failed;

        return HTNOperatorStatus.Finished;
    }
}
```

**Using it in YAML:**

```yaml
- !type:HTNPrimitiveTask
  operator: !type:PickUpToolOperator
    tag: Bucket

- !type:HTNPrimitiveTask
  operator: !type:PickUpToolOperator
    stow: true
```

### Step 3: Create Custom Preconditions

Preconditions gate whether an entire branch is valid during planning.

**Example — HasSeedPrecondition** (checks hand + backpack):

```csharp
public sealed partial class HasSeedPrecondition : HTNPrecondition
{
    [Dependency] private readonly IEntityManager _entMan = default!;

    [DataField]
    public bool Invert;    // Reusable: true = "does NOT have seed"

    public override bool IsMet(NPCBlackboard blackboard)
    {
        if (!blackboard.TryGetValue<EntityUid>(NPCBlackboard.Owner, out var owner, _entMan))
            return Invert;

        // Check active hand
        var handsSystem = _entMan.System<SharedHandsSystem>();
        if (handsSystem.TryGetActiveItem(owner, out var activeItem) &&
            _entMan.HasComponent<SeedComponent>(activeItem.Value))
            return !Invert;

        // Check backpack storage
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
```

**Using it in YAML:**

```yaml
# Only runs if NPC HAS a seed
- !type:HTNPrimitiveTask
  preconditions:
    - !type:HasSeedPrecondition
  operator: !type:UtilityOperator
    proto: NearbyEmptyTrays

# Only runs if NPC does NOT have a seed
- !type:HTNPrimitiveTask
  preconditions:
    - !type:HasSeedPrecondition
      invert: true
  operator: !type:PickUpToolOperator
    stow: true
```

### Step 4: Write the HTN Behavior Tree

Assemble your operators, preconditions, and queries into a prioritized behavior tree.

**The Gardener's full tree** (`Resources/Prototypes/NPCs/Botany/gardener.yml`):

```
GardenerCompound (root selector)
|
+-- Branch 1: GardenerWaterCompound (highest priority)
|   Find dry tray -> Get bucket -> Move -> Use bucket on tray
|
+-- Branch 2: GardenerWeedCompound
|   Find weedy tray -> Get hoe -> Move -> Use hoe on tray
|
+-- Branch 3: GardenerHarvestCompound
|   Find harvestable tray -> Stow tool (empty hand) -> Move -> Interact
|
+-- Branch 4: GardenerPlantSeedCompound
|   [Precondition: has seed] -> Find empty tray -> Get seed -> Move -> Plant
|
+-- Branch 5: GardenerGetSeedCompound
|   [Precondition: no seed] -> Stow tool -> Find vendor -> Move -> Vend -> Stow seed
|
+-- Branch 6: IdleCompound (fallback)
    Wander randomly
```

### Step 5: Create the NPC Entity Prototype

**StartingGear** defines what the NPC wears and carries:

```yaml
- type: startingGear
  id: GardenerNPCGear
  equipment:
    jumpsuit: ClothingUniformJumpsuitHydroponics
    shoes: ClothingShoesColorBrown
    back: ClothingBackpackHydroponics
  storage:
    back:                          # Items placed IN the backpack
      - GardenerBucket
      - HydroponicsToolMiniHoe
```

**Entity prototype** defines the NPC itself:

```yaml
- type: entity
  name: gardener
  parent: MobHuman                 # Humanoid with full body, hands, inventory
  id: MobGardener
  components:
  - type: NpcFactionMember         # Faction alignment
    factions:
      - NanoTrasen
  - type: Loadout                  # Apply starting gear
    prototypes:
      - GardenerNPCGear
  - type: InputMover               # Required for NPC movement
  - type: MobMover                 # Required for NPC movement
  - type: HTN                      # The brain
    rootTask:
      task: GardenerCompound       # Points to the HTN behavior tree
```

**Required components for humanoid NPCs:**
- `InputMover` + `MobMover` — without these, the NPC can't walk
- `HTN` with `rootTask` — the behavior tree entry point
- `NpcFactionMember` — determines friend/foe relationships
- `Loadout` — applies gear on spawn

**Inherited from MobHuman (no need to add):**
- `ComplexInteraction` — required for `InteractHand` events (harvesting, etc.)
- `Hands`, `Inventory`, `Body` — physical capabilities

### Step 6: Create a Spawner

Add a spawner marker so the NPC can be placed on maps:

```yaml
- type: entity
  parent: MarkerBase
  id: SpawnMobGardener
  name: gardener spawner
  components:
  - type: Sprite
    layers:
    - state: green
    - sprite: Mobs/Species/Human/parts.rsi    # Preview sprite
      state: full
    - sprite: Clothing/Uniforms/Jumpsuit/hydro.rsi
      state: equipped-INNERCLOTHING
  - type: ConditionalSpawner
    prototypes:
    - MobGardener
```

**Placing on a map:**
1. Launch the game, open console (`~`)
2. Run: `mapping <unused_id> /Maps/box.yml`
3. Entity Spawn panel -> search "SpawnMobGardener"
4. Click to place in the desired location
5. Save: `savemap <id> /Maps/box.yml`

### Step 7: Custom Tools (Optional)

If your NPC needs special items, create entity prototypes.

**Example — GardenerBucket** (self-refilling bucket):

```yaml
- type: entity
  parent: Bucket
  id: GardenerBucket
  name: gardener's bucket
  description: A self-refilling bucket. The water never seems to run out.
  components:
  - type: SolutionRegeneration       # Auto-refills over time
    solution: drink                   # Which solution to regenerate
    generated:
      reagents:
      - ReagentId: Water
        Quantity: 100                 # Units per tick
    duration: 1                       # Seconds between ticks
  - type: SolutionContainerManager
    solutions:
      drink:
        maxVol: 250
        reagents:
        - ReagentId: Water
          Quantity: 250               # Starts full
```

Pattern from: `Resources/Prototypes/Entities/Structures/Furniture/sink.yml`

---

## 4. Key Lessons and Gotchas

### Interaction System Chain

When `InteractWithOperator` calls `UserInteraction()`:

```
UserInteraction()
  |
  +-- Item in hand? --> InteractUsing event
  |     |
  |     +-- Handled? (hoe on tray, seed on tray) --> Done
  |     |
  |     +-- Not handled? --> AfterInteractEvent
  |           |
  |           +-- SolutionTransferSystem (bucket -> tray water)
  |
  +-- Empty hand? --> InteractHand event (requires ComplexInteraction!)
        |
        +-- PlantHolderSystem.DoHarvest()
```

**Key insight:** `InteractHand` (empty hand interaction) requires the `ComplexInteractionComponent` on the user entity. Without it, the event never fires. `MobHuman` inherits this from `BaseSpeciesAppearance`, but test entities need it explicitly.

### WaterLevel vs Soil Solution

When a bucket waters a tray:
1. `SolutionTransferSystem` moves water from bucket's "drink" solution to tray's "soil" solution
2. `PlantHolderSystem.UpdateReagents()` processes the soil solution and updates `WaterLevel`
3. `UpdateReagents` only runs during periodic `Update()` ticks (~3 seconds apart)

**In tests:** Check soil solution volume directly instead of `WaterLevel`, since ticks may not have run.

### The Two-Target Problem

**Problem:** Two `UtilityOperator`s in one branch overwrite `Target`/`TargetCoordinates`. You can't "find a vendor AND find an empty tray" in a single branch.

**Solution:** Split into two branches linked by a precondition:

```
Branch: GetSeed (lower priority)
  Precondition: HasSeedPrecondition(invert: true)   # No seed? Go get one
  1. Stow tool
  2. UtilityOperator -> find vendor (sets Target to vendor)
  3. Move to vendor
  4. VendSeedOperator
  5. Stow seed to backpack

Branch: PlantSeed (higher priority)
  Precondition: HasSeedPrecondition                  # Have seed? Plant it
  1. UtilityOperator -> find empty tray (sets Target to tray)
  2. PickUpSeedOperator (get seed from backpack)
  3. Move to tray
  4. InteractWithOperator (plant seed)
```

The precondition links the two branches: GetSeed acquires a seed and stows it, then PlantSeed retrieves it later.

### Bypassing BUIs for NPCs

Vending machines, chem dispensers, and other machines use BUIs (Bound User Interfaces) that NPCs can't interact with. Create custom operators that programmatically access the underlying systems instead.

**Example:** `VendSeedOperator` bypasses the MegaSeed vending UI by directly calling `GetAvailableInventory()` and spawning the item:

```csharp
var available = _vendingSystem.GetAvailableInventory(vendor, vendComp);
var entry = _random.Pick(available);
var seed = _entMan.SpawnEntity(entry.ID, xform.Coordinates);
_handsSystem.TryPickupAnyHand(owner, seed, checkActionBlocker: false, animate: false);
entry.Amount--;
```

---

## 5. Testing Patterns

### Integration Test Structure

```csharp
[TestFixture]
public sealed class MyNPCTest
{
    // Inline entity prototypes for testing (avoids depending on game prototypes)
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: TestMob
  components:
  - type: Hands
  - type: Inventory
    templateId: human
  - type: ComplexInteraction
";

    [Test]
    public async Task MyOperator_DoesTheThing()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        // Resolve dependencies
        var entMan = server.ResolveDependency<IEntityManager>();
        var sysManager = server.ResolveDependency<IEntitySystemManager>();
        var handsSystem = entMan.System<SharedHandsSystem>();
        var testMap = await pair.CreateTestMap();
        var coords = testMap.GridCoords;

        // Run on server thread
        await server.WaitPost(() =>
        {
            // Spawn test entities
            var npc = entMan.SpawnEntity("TestMob", coords);
            handsSystem.AddHand(npc, "right", HandLocation.Right);

            // Set up operator
            var op = new MyOperator();
            op.SomeField = "value";
            op.Initialize(sysManager);

            // Set up blackboard
            var blackboard = new NPCBlackboard();
            blackboard.SetValue(NPCBlackboard.Owner, npc);

            // Run and assert
            var status = op.Update(blackboard, 0f);
            Assert.That(status, Is.EqualTo(HTNOperatorStatus.Finished));
        });

        await pair.CleanReturnAsync();
    }
}
```

### Testing Interactions

To test NPC interactions with entities (watering, weeding, planting):

```csharp
var interactionSystem = entMan.System<SharedInteractionSystem>();

// Simulate NPC using item-in-hand on a target
var targetXform = entMan.GetComponent<TransformComponent>(target);
interactionSystem.UserInteraction(npc, targetXform.Coordinates, target,
    checkCanInteract: false, checkAccess: false, checkCanUse: false);
```

**Important flags:**
- `checkCanInteract: false` — Skip action blocker checks (NPC has no player input)
- `checkAccess: false` — Skip range/obstruction checks (test entities are co-located)
- `checkCanUse: false` — Skip use-in-hand checks

### What to Assert

| Action | What to check |
|--------|--------------|
| Watering | Soil solution volume increased (NOT `WaterLevel`) |
| Weeding | `PlantHolderComponent.WeedLevel` decreased |
| Harvesting | `PlantHolderComponent.Harvest` is `false` |
| Planting | `PlantHolderComponent.Seed` is not `null` |
| Tool pickup | `handsSystem.TryGetActiveItem()` returns expected item |
| Stowing | Item is in `storageComp.Container` |

### Running Tests

```bash
# All botany NPC tests
dotnet test Content.IntegrationTests --filter "FullyQualifiedName~NPC.Botany"

# Specific test class
dotnet test Content.IntegrationTests --filter "FullyQualifiedName~GardenerBehavior"
```

---

## 6. Complete File Reference

### Custom C# Files

| File | Purpose |
|------|---------|
| `Content.Server/NPC/HTN/PrimitiveTasks/Operators/Botany/PickUpToolOperator.cs` | Get/stow tools from backpack by tag |
| `Content.Server/NPC/HTN/PrimitiveTasks/Operators/Botany/PickUpSeedOperator.cs` | Get seed packets from backpack by component |
| `Content.Server/NPC/HTN/PrimitiveTasks/Operators/Botany/VendSeedOperator.cs` | Dispense seed from vending machine |
| `Content.Server/NPC/HTN/Preconditions/HasSeedPrecondition.cs` | Check for seed in hand or backpack |
| `Content.Server/NPC/Queries/Considerations/TargetNeedsWaterCon.cs` | Score trays needing water |
| `Content.Server/NPC/Queries/Considerations/TargetNeedsWeedingCon.cs` | Score trays needing weeding |
| `Content.Server/NPC/Queries/Considerations/TargetHarvestReadyCon.cs` | Score harvest-ready trays |
| `Content.Server/NPC/Queries/Considerations/TargetTrayEmptyCon.cs` | Score empty/unplanted trays |
| `Content.Server/NPC/Queries/Considerations/TargetSeedVendorCon.cs` | Score seed vending machines |

### YAML Prototypes

| File | Purpose |
|------|---------|
| `Resources/Prototypes/NPCs/Botany/gardener.yml` | HTN behavior tree (6 branches) |
| `Resources/Prototypes/NPCs/Botany/utility_queries.yml` | 5 utility queries |
| `Resources/Prototypes/Entities/Mobs/NPCs/gardener.yml` | NPC entity + starting gear |
| `Resources/Prototypes/Entities/Objects/Specific/Hydroponics/gardener_tools.yml` | GardenerBucket |
| `Resources/Prototypes/Entities/Markers/Spawners/bots.yml` | SpawnMobGardener (added) |

### Test Files

| File | Tests |
|------|-------|
| `Content.IntegrationTests/Tests/NPC/Botany/GardenerBucketTest.cs` | Bucket auto-refill, overfill prevention |
| `Content.IntegrationTests/Tests/NPC/Botany/VendSeedOperatorTest.cs` | Seed vending, empty vendor failure |
| `Content.IntegrationTests/Tests/NPC/Botany/GardenerQueryTest.cs` | All 5 utility queries |
| `Content.IntegrationTests/Tests/NPC/Botany/PickUpToolOperatorTest.cs` | Tool get/stow operations |
| `Content.IntegrationTests/Tests/NPC/Botany/GardenerBehaviorTest.cs` | Watering, weeding, harvesting |
| `Content.IntegrationTests/Tests/NPC/Botany/GardenerPlantingTest.cs` | Seed pickup, planting |

### Key SS14 Reference Files

| File | Why it matters |
|------|---------------|
| `Content.Server/NPC/HTN/PrimitiveTasks/HTNOperator.cs` | Operator base class |
| `Content.Server/NPC/HTN/Preconditions/HTNPrecondition.cs` | Precondition base class |
| `Content.Server/NPC/NPCBlackboard.cs` | Blackboard keys and defaults |
| `Content.Shared/Interaction/SharedInteractionSystem.cs` | Full interaction chain |
| `Content.Server/Botany/Systems/PlantHolderSystem.cs` | Plant interaction handlers |
| `Resources/Prototypes/NPCs/cleanbot.yml` | Reference HTN pattern (simple bot) |
| `Resources/Prototypes/Entities/Mobs/NPCs/human.yml` | Humanoid NPC patterns |
| `Resources/Prototypes/Body/species_appearance.yml` | Where ComplexInteraction is inherited |
