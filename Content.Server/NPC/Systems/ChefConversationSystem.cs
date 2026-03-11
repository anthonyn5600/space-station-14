using System.Linq;
using Content.Server.Chat.Systems;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Chat;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Kitchen;
using Content.Shared.Speech;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.NPC.Systems;

/// <summary>
/// Runs before NPCSystem so the HTN blackboard clone always has up-to-date chef state.
/// </summary>
public sealed class ChefConversationSystem : EntitySystem
{
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly IPrototypeManager _protoMan = default!;
    private SharedHandsSystem _handsSystem = default!;
    private SharedPhysicsSystem _physics = default!;
    private ChatSystem _chatSystem = default!;

    /// <summary>
    /// Maps display name → recipe prototype ID (e.g. "bun" → "RecipeBun").
    /// </summary>
    private readonly Dictionary<string, string> _recipeNameToId = new();
    private readonly HashSet<string> _knownRecipes = new();

    public override void Initialize()
    {
        base.Initialize();
        _handsSystem = EntityManager.System<SharedHandsSystem>();
        _physics = EntityManager.System<SharedPhysicsSystem>();
        _chatSystem = EntityManager.System<ChatSystem>();
        UpdatesBefore.Add(typeof(NPCSystem));
        SubscribeLocalEvent<ChefConversationComponent, ListenEvent>(OnHeardSpeech);
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);

        BuildRecipeIndex();
    }

    /// <summary>
    /// Syncs chef task status and holding state to the HTN blackboard every tick.
    /// This ensures the blackboard clone used in HTN planning (background thread) has
    /// correct data without needing to access entity components from the planning thread.
    /// </summary>
    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<ChefConversationComponent, HTNComponent>();
        while (query.MoveNext(out var uid, out var conv, out var htn))
        {
            var status = conv.CurrentTask?.Status ?? (CookTaskStatus)(-1);
            htn.Blackboard.SetValue("ChefTaskStatus", (int)status);

            var holdingItem = _handsSystem.EnumerateHeld(uid).Any();
            htn.Blackboard.SetValue("ChefHoldingItem", holdingItem);

            // Stuck detection: track how long the task stays on the same status.
            // Must run on the main thread (not the planning thread) because
            // _timing.CurTime is unreliable on background threads.
            var isStuck = false;
            if (conv.CurrentTask != null)
            {
                var currentStatus = conv.CurrentTask.Status;
                if (conv.LastObservedStatus != currentStatus)
                {
                    conv.LastObservedStatus = currentStatus;
                    conv.LastStatusChangeTime = _timing.CurTime;
                }
                else
                {
                    isStuck = _timing.CurTime > conv.LastStatusChangeTime + TimeSpan.FromSeconds(30);
                }
            }
            else
            {
                conv.LastObservedStatus = null;
            }
            // When stuck for 30s on any status, teleport the chef back to the
            // kitchen zone so it can re-plan from a known-good position.
            // Common causes: chef visited gardener and can't pathfind back,
            // or GatherRaw target is behind a wall.
            if (isStuck)
            {
                var xformSystem = EntityManager.System<SharedTransformSystem>();

                // Find the kitchen zone marker to teleport home.
                var zoneQuery = EntityQueryEnumerator<KitchenZoneMarkerComponent, TransformComponent>();
                if (zoneQuery.MoveNext(out _, out _, out var zoneXform))
                {
                    xformSystem.SetCoordinates(uid, zoneXform.Coordinates);
                }

                // For GatherRaw, also teleport the unreachable item to the chef
                // so it can be picked up immediately after re-plan.
                if (conv.CurrentTask?.Status == CookTaskStatus.GatherRaw
                    && htn.Blackboard.TryGetValue<EntityUid>("Target", out var target, EntityManager)
                    && EntityManager.EntityExists(target))
                {
                    var ownerXform = EntityManager.GetComponent<TransformComponent>(uid);
                    xformSystem.SetCoordinates(target, ownerXform.Coordinates);
                }

                // Cancel the current plan so the planner re-runs from the new position.
                htn.PlanningToken?.Cancel();
                htn.PlanningToken = null;
                htn.PlanningJob = null;
                htn.Plan = null;

                // Reset stuck timer so the task can continue.
                conv.LastStatusChangeTime = _timing.CurTime;
                isStuck = false;
            }

            htn.Blackboard.SetValue("ChefTaskStuck", isStuck);

            // Zero velocity when chef has no active steering to prevent physics drift
            // between plan transitions (MoveToOperator unregisters steering but doesn't
            // zero velocity, causing the chef to coast off the kitchen area).
            if (!HasComp<NPCSteeringComponent>(uid) &&
                TryComp<PhysicsComponent>(uid, out var physics) &&
                physics.LinearVelocity.LengthSquared() > 0.001f)
            {
                _physics.SetLinearVelocity(uid, System.Numerics.Vector2.Zero, body: physics);
            }
        }

    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<FoodRecipePrototype>())
            BuildRecipeIndex();
    }

    private void BuildRecipeIndex()
    {
        _recipeNameToId.Clear();
        _knownRecipes.Clear();

        foreach (var recipe in _protoMan.EnumeratePrototypes<FoodRecipePrototype>())
        {
            // Use the recipe Name (localized display name) as the key.
            // Fall back to the ID if name is empty.
            var displayName = recipe.Name.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(displayName))
                continue;

            // Strip " recipe" suffix if present.
            if (displayName.EndsWith(" recipe"))
                displayName = displayName[..^7];

            displayName = displayName.Trim();
            if (string.IsNullOrEmpty(displayName))
                continue;

            _recipeNameToId.TryAdd(displayName, recipe.ID);
            _knownRecipes.Add(displayName);
        }
    }

    /// <summary>
    /// Resolves a recipe display name to its prototype ID.
    /// </summary>
    public string? GetRecipeId(string recipeName)
    {
        return _recipeNameToId.GetValueOrDefault(recipeName);
    }

    private void OnHeardSpeech(EntityUid uid, ChefConversationComponent comp, ListenEvent args)
    {
        // Check if this is a gardener confirming a crop request.
        if (HasComp<GardenerConversationComponent>(args.Source))
        {
            var lower = args.Message.ToLowerInvariant();
            if (lower.Contains("sure") || lower.Contains("i'll get") || lower.Contains("i'll grow")
                || lower.Contains("already") || lower.Contains("in progress"))
            {
                comp.GardenerConfirmed = true;
            }
            return;
        }

        // Rate limiting.
        var now = _timing.CurTime;
        if (comp.PlayerCooldowns.TryGetValue(args.Source, out var nextAllowed) && now < nextAllowed)
            return;

        comp.PlayerCooldowns[args.Source] = now + TimeSpan.FromSeconds(comp.CooldownSeconds);

        var result = ChefIntentParser.Parse(args.Message, _knownRecipes);
        HandleIntent(uid, comp, args.Source, result);
    }

    private void HandleIntent(EntityUid uid, ChefConversationComponent comp, EntityUid player, ChefIntentResult result)
    {
        switch (result.Intent)
        {
            case ChefIntent.Cook:
                HandleCookRequest(uid, comp, player, result);
                break;
            case ChefIntent.Cancel:
                HandleCancelRequest(uid, comp, player);
                break;
            case ChefIntent.Menu:
                HandleMenuRequest(uid, comp, player);
                break;
            case ChefIntent.Status:
                HandleStatusRequest(uid, comp, player);
                break;
            case ChefIntent.Greet:
                break;
            case ChefIntent.Unknown:
                break;
        }
    }

    private void HandleCookRequest(EntityUid uid, ChefConversationComponent comp, EntityUid player, ChefIntentResult result)
    {
        foreach (var recipeName in result.RecipeNames)
        {
            // Resolve recipe name to prototype ID.
            var recipeId = GetRecipeId(recipeName);
            if (recipeId == null)
                continue;

            // Check for duplicate order from same player.
            var duplicate = false;
            foreach (var order in comp.PriorityQueue)
            {
                if (order.Requester == player && order.RecipeName == recipeName)
                {
                    duplicate = true;
                    break;
                }
            }

            if (duplicate)
                continue;

            comp.PriorityQueue.Add(new ChefOrder
            {
                Requester = player,
                RecipeName = recipeName,
                RecipeId = recipeId,
                Status = ChefOrderStatus.Pending
            });
        }
    }

    private void HandleCancelRequest(EntityUid uid, ChefConversationComponent comp, EntityUid player)
    {
        comp.PriorityQueue.RemoveAll(o => o.Requester == player && o.Status == ChefOrderStatus.Pending);
    }

    private void HandleMenuRequest(EntityUid uid, ChefConversationComponent comp, EntityUid player)
    {
        // TODO: Send chat message listing available recipes.
    }

    private void HandleStatusRequest(EntityUid uid, ChefConversationComponent comp, EntityUid player)
    {
        // TODO: Send chat message with current task status.
    }
}

// ── Intent Parser ───────────────────────────────────────────────

public enum ChefIntent
{
    Cook,
    Status,
    Menu,
    Cancel,
    Greet,
    Unknown
}

public sealed class ChefIntentResult
{
    public ChefIntent Intent;
    public List<string> RecipeNames = new();
}

public static class ChefIntentParser
{
    private static readonly (ChefIntent Intent, string[] Keywords)[] IntentPatterns =
    {
        (ChefIntent.Cancel, new[] { "cancel", "nevermind", "never mind", "forget it", "scratch that", "don't bother" }),
        (ChefIntent.Menu, new[] { "what can you", "what do you", "menu", "options", "what's available", "what you got" }),
        (ChefIntent.Status, new[] { "status", "what are you making", "how's it", "progress", "done yet", "ready yet", "update" }),
        (ChefIntent.Cook, new[] { "cook", "make", "prepare", "whip up", "fix me", "i'd like", "could you", "i want" }),
        (ChefIntent.Greet, new[] { "hello", "hi ", "hey", "howdy", "good morning", "greetings", "sup", "yo " }),
    };

    public static ChefIntentResult Parse(string message, IReadOnlySet<string> knownRecipes)
    {
        var result = new ChefIntentResult { Intent = ChefIntent.Unknown };

        if (string.IsNullOrWhiteSpace(message))
            return result;

        var lower = message.ToLowerInvariant();

        foreach (var (intent, keywords) in IntentPatterns)
        {
            foreach (var keyword in keywords)
            {
                if (lower.Contains(keyword))
                {
                    result.Intent = intent;

                    if (intent == ChefIntent.Cook)
                        result.RecipeNames = ExtractRecipeNames(lower, knownRecipes);

                    return result;
                }
            }
        }

        return result;
    }

    private static List<string> ExtractRecipeNames(string lowerMessage, IReadOnlySet<string> knownRecipes)
    {
        // Find all matching recipe names with their positions.
        var matches = new List<(string Name, int Index)>();
        foreach (var recipe in knownRecipes)
        {
            var idx = lowerMessage.IndexOf(recipe, StringComparison.Ordinal);
            if (idx >= 0)
                matches.Add((recipe, idx));
        }

        // Sort by length descending so longer matches take priority.
        matches.Sort((a, b) => b.Name.Length.CompareTo(a.Name.Length));

        // Remove shorter matches that overlap with longer ones.
        var result = new List<string>();
        var claimed = new List<(int Start, int End)>();

        foreach (var (name, index) in matches)
        {
            var end = index + name.Length;
            var overlaps = false;
            foreach (var (cs, ce) in claimed)
            {
                if (index < ce && end > cs)
                {
                    overlaps = true;
                    break;
                }
            }

            if (!overlaps)
            {
                result.Add(name);
                claimed.Add((index, end));
            }
        }

        return result;
    }
}
