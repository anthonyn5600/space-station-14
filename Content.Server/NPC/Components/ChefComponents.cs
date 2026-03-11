namespace Content.Server.NPC.Components;

/// <summary>
/// Marker component placed in the kitchen area to define the chef NPC's work zone.
/// The chef will only use equipment within range of a KitchenZoneMarker entity.
/// </summary>
[RegisterComponent]
public sealed partial class KitchenZoneMarkerComponent : Component
{
    [DataField]
    public float Radius = 15f;
}

/// <summary>
/// Marker component added to specific table entities by the mapper.
/// The chef places finished food on tables with this marker.
/// One marker per table tile — no radius, explicit per-tile selection.
/// </summary>
[RegisterComponent]
public sealed partial class ServingTableMarkerComponent : Component
{
    /// <summary>
    /// Maximum number of food items allowed on this table before it's considered full.
    /// </summary>
    [DataField]
    public int MaxItemsPerTable = int.MaxValue;
}

/// <summary>
/// Tracks chef NPC conversation state, active cook tasks, and player orders.
/// </summary>
[RegisterComponent]
public sealed partial class ChefConversationComponent : Component
{
    /// <summary>
    /// Player-requested recipes (priority queue).
    /// </summary>
    [ViewVariables]
    public List<ChefOrder> PriorityQueue = new();

    /// <summary>
    /// The current autonomous cook task the chef is working on.
    /// </summary>
    [ViewVariables]
    public CookTask? CurrentTask;

    /// <summary>
    /// Per-player cooldown to prevent chat spam.
    /// </summary>
    [ViewVariables]
    public Dictionary<EntityUid, TimeSpan> PlayerCooldowns = new();

    [DataField]
    public float CooldownSeconds = 3f;

    /// <summary>
    /// Index for cycling through autonomous recipe plans (round-robin).
    /// </summary>
    [ViewVariables]
    public int AutoRecipeIndex;

    /// <summary>
    /// Maximum number of each recipe output allowed on serving tables before the chef
    /// stops making that recipe. Chef idles when all recipes are at cap.
    /// </summary>
    [DataField]
    public int MaxPerRecipe = 5;

    /// <summary>
    /// Set to true when the gardener NPC confirms a crop request.
    /// Reset to false when a new request is made.
    /// </summary>
    [ViewVariables]
    public bool GardenerConfirmed;

    /// <summary>
    /// How many seconds the chef waits at round start before acting autonomously.
    /// Player orders are still accepted during this delay.
    /// </summary>
    [DataField]
    public float StartupDelay = 5f;

    /// <summary>
    /// Timestamp when the chef first tried to act. Used with <see cref="StartupDelay"/>.
    /// </summary>
    [ViewVariables]
    public TimeSpan? FirstPlanTime;

    /// <summary>
    /// Last observed task status, used to detect stuck tasks.
    /// </summary>
    public CookTaskStatus? LastObservedStatus;

    /// <summary>
    /// When the last status change was observed.
    /// </summary>
    public TimeSpan LastStatusChangeTime;
}

public sealed class ChefOrder
{
    public EntityUid Requester;
    public string RequesterName = "";
    public string RecipeName = "";
    public string RecipeId = "";
    public ChefOrderStatus Status = ChefOrderStatus.Pending;
}

public enum ChefOrderStatus
{
    Pending,
    Cooking,
    Ready
}

public sealed class CookTask
{
    public string RecipeId = "";
    public string RecipeName = "";
    public List<CraftStep> Steps = new();
    public int CurrentStepIndex;
    public CookTaskStatus Status = CookTaskStatus.GatherRaw;

    /// <summary>
    /// The player who requested this, if any (null for autonomous).
    /// </summary>
    public EntityUid? Requester;

    // Phase 2: intermediate mixing.

    /// <summary>
    /// Expected product entity prototype from reagent mixing (e.g. "FoodDough").
    /// </summary>
    public string? IntermediateProduct;

    /// <summary>
    /// Reagents that need to be poured into the mixing bowl.
    /// </summary>
    public List<ReagentNeed> ReagentNeeds = new();

    /// <summary>
    /// The beaker/bowl entity used for mixing reagents.
    /// </summary>
    public EntityUid? MixingBowl;

    // Phase 2: vending.

    /// <summary>
    /// Items that need to be vended from machines.
    /// </summary>
    public List<VendingNeed> VendingNeeds = new();

    /// <summary>
    /// The microwave entity used for cooking. Stored when cooking starts
    /// so the chef returns to the same microwave to collect results.
    /// </summary>
    public EntityUid? Microwave;

    // Multi-tier recipe support (e.g., burger = bun sub-recipe + main recipe).

    /// <summary>
    /// The final recipe to cook after the sub-recipe completes (e.g., "RecipePlainBurger").
    /// When set, RecipeId initially holds the sub-recipe ID (e.g., "RecipeBun").
    /// </summary>
    public string? MainRecipeId;

    /// <summary>
    /// True after the first microwave pass (sub-recipe) completes.
    /// </summary>
    public bool SubRecipeComplete;

    /// <summary>
    /// Extra ingredients that need to be gathered from any source (vendor, locker, ground).
    /// </summary>
    public List<ExtraIngredientNeed> ExtraIngredients = new();

    // Gardener cooperation fields.

    /// <summary>
    /// The crop name the chef needs the gardener to grow (e.g., "wheat").
    /// Set when ingredients are missing and a crop mapping exists.
    /// </summary>
    public string? NeededCrop;

    /// <summary>
    /// The produce prototype the chef expects from the gardener (e.g., "WheatBushel").
    /// </summary>
    public string? NeededProduce;
}

public enum CookTaskStatus
{
    GatherVendItems,
    PrepareIntermediates,
    GatherRaw,
    LoadMicrowave,
    Cooking,
    CollectResult,
    GatherExtraIngredients,
    PlaceOnTable,
    RequestGardener,
    WaitForGardener,
    Complete
}

public sealed class CraftStep
{
    public CraftStepType Type;
    public string? TargetItem;
    public string? ResultItem;
    public bool Completed;
}

public enum CraftStepType
{
    VendItem,
    MixReagents,
    Slice,
    Roll,
    Microwave
}

public sealed class ReagentNeed
{
    public string ReagentId = "";
    public float Amount;
    public bool Poured;
}

public sealed class VendingNeed
{
    public string ItemPrototype = "";
    public string VendorPrototype = "";
    public bool Vended;
}

public sealed class ExtraIngredientNeed
{
    public string ItemPrototype = "";
    public bool Retrieved;
}
