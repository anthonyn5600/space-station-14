using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Content.Server.Botany;
using Content.Server.Botany.Components;
using Content.Server.Chat.Systems;
using Content.Server.LLM;
using Content.Server.NPC.Components;
using Content.Server.NPC.HTN;
using Content.Shared.Chat;
using Content.Shared.IdentityManagement;
using Content.Shared.SmartFridge;
using Content.Shared.Speech;
using Content.Shared.Speech.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server.NPC.Systems;

/// <summary>
/// Handles gardener NPC conversation: listens to player speech, parses intents,
/// manages plant orders, and responds with template text or optional LLM-generated responses.
/// </summary>
public sealed class GardenerConversationSystem : EntitySystem
{
    [Dependency] private readonly IPrototypeManager _protoManager = default!;
    [Dependency] private readonly IGameTiming _timing = default!;
    [Dependency] private readonly ChatSystem _chat = default!;

    private OllamaService _ollama = default!;
    private readonly SemaphoreSlim _llmSemaphore = new(3, 3);
    private EntityLookupSystem _lookup = default!;
    private SharedContainerSystem _containerSystem = default!;
    private SharedTransformSystem _xformSystem = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<GardenerConversationComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<GardenerConversationComponent, ListenEvent>(OnHeardSpeech);

        _ollama = new OllamaService();
        IoCManager.InjectDependencies(_ollama);
        _ollama.Initialize();

        _lookup = EntityManager.System<EntityLookupSystem>();
        _containerSystem = EntityManager.System<SharedContainerSystem>();
        _xformSystem = EntityManager.System<SharedTransformSystem>();
    }

    private void OnStartup(EntityUid uid, GardenerConversationComponent comp, ComponentStartup args)
    {
        BuildPlantNameMap(comp);

        // Ensure the NPC can hear speech.
        EnsureComp<ActiveListenerComponent>(uid);
    }

    /// <summary>
    /// Builds the plant name → seed prototype mapping from all registered SeedPrototypes.
    /// </summary>
    private void BuildPlantNameMap(GardenerConversationComponent comp)
    {
        comp.PlantNameMap.Clear();
        comp.SeedPacketMap.Clear();

        foreach (var seedProto in _protoManager.EnumeratePrototypes<SeedPrototype>())
        {
            var lowerName = seedProto.ID.ToLowerInvariant();
            comp.PlantNameMap[lowerName] = seedProto.ID;
            comp.SeedPacketMap[seedProto.ID] = seedProto.PacketPrototype;
        }
    }

    private void OnHeardSpeech(EntityUid uid, GardenerConversationComponent comp, ListenEvent args)
    {
        // Don't listen to self.
        if (args.Source == uid)
            return;

        // Rate limit per player.
        if (comp.PlayerCooldowns.TryGetValue(args.Source, out var nextAllowed) && _timing.CurTime < nextAllowed)
            return;

        comp.PlayerCooldowns[args.Source] = _timing.CurTime + TimeSpan.FromSeconds(comp.CooldownSeconds);

        // Parse the message.
        var knownPlants = new HashSet<string>(comp.PlantNameMap.Keys);
        var result = GardenerIntentParser.Parse(args.Message, knownPlants);

        HandleIntent(uid, comp, args.Source, args.Message, result);
    }

    private void HandleIntent(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, string rawMessage, GardenerIntentResult result)
    {
        // Process the intent (side effects: order creation, status changes, etc.)
        // and get the template response.
        var templateResponse = result.Intent switch
        {
            GardenerIntent.Grow => HandleGrow(npc, comp, speaker, result.PlantNames),
            GardenerIntent.Status => HandleStatus(npc, comp, speaker, result.PlantName),
            GardenerIntent.Deliver => HandleDeliver(npc, comp, speaker, result.PlantName, result.Quantity),
            GardenerIntent.SpeedUp => HandleSpeedUp(npc, comp, speaker, result.PlantName),
            GardenerIntent.Cancel => HandleCancel(npc, comp, speaker, result.PlantName),
            GardenerIntent.List => HandleList(npc, comp),
            GardenerIntent.Greet => "Hey there! I'm the station gardener. Need me to grow something for you?",
            _ => "Sorry, I didn't quite get that. Try asking me to grow something!",
        };

        if (templateResponse == null)
            return;

        // If LLM is enabled, try to get a natural response asynchronously.
        if (_ollama.IsEnabled)
        {
            var context = BuildLlmContext(npc, comp, speaker, result, templateResponse);
            _ = RespondWithLlmAsync(npc, rawMessage, context, templateResponse);
        }
        else
        {
            Speak(npc, templateResponse);
        }
    }

    /// <summary>
    /// Builds context string for the LLM about the current conversation state.
    /// </summary>
    public string BuildLlmContext(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, GardenerIntentResult result, string templateResponse)
    {
        var speakerName = Identity.Name(speaker, EntityManager);
        var intent = result.Intent.ToString();
        var plant = result.PlantName ?? "unknown";

        var sb = new System.Text.StringBuilder();
        sb.Append($"Player '{speakerName}' ({intent} intent, plant: {plant}). ");

        var playerOrders = comp.Orders.Where(o => o.Requester == speaker).ToList();
        if (playerOrders.Count > 0)
        {
            const int maxOrders = 10;
            sb.Append("Their orders: ");
            foreach (var order in playerOrders.Take(maxOrders))
            {
                sb.Append($"{order.PlantName} ({GetStatusText(order)})");
                if (order.Status == OrderStatus.Growing && order.TrayEntity is { } tray
                    && TryComp<PlantHolderComponent>(tray, out var holder)
                    && holder.Seed != null)
                {
                    var pct = holder.Age * 100 / Math.Max(holder.Seed.Maturation, 1);
                    sb.Append($", ~{pct}% grown");
                }
                sb.Append("; ");
            }
            if (playerOrders.Count > maxOrders)
                sb.Append($"and {playerOrders.Count - maxOrders} more orders. ");
        }
        else
        {
            sb.Append("They have no active orders. ");
        }

        // Available crops (capped to prevent context overflow)
        if (comp.PlantNameMap.Count > 0)
        {
            const int maxCrops = 20;
            var allCrops = comp.PlantNameMap.Keys.OrderBy(k => k).ToList();
            var displayCrops = string.Join(", ", allCrops.Take(maxCrops));
            if (allCrops.Count > maxCrops)
                displayCrops += $", and {allCrops.Count - maxCrops} more";
            sb.Append($"Available crops: {displayCrops}. ");
        }

        // Fridge inventory for this player
        var fridgeItems = new Dictionary<string, int>();
        foreach (var order in playerOrders)
        {
            if ((order.Status == OrderStatus.InFridge || order.Status == OrderStatus.Growing)
                && !fridgeItems.ContainsKey(order.PlantName))
            {
                var count = CountProduceInFridge(npc, speaker, order.PlantName);
                if (count > 0)
                    fridgeItems[order.PlantName] = count;
            }
        }
        if (fridgeItems.Count > 0)
        {
            var inv = string.Join(", ", fridgeItems.Select(kv => $"{kv.Value} {kv.Key}"));
            sb.Append($"Fridge inventory for this player: {inv}. ");
        }

        sb.Append($"IMPORTANT - The factual answer is: \"{templateResponse}\". ");
        sb.Append("Rephrase this in your own gardener personality. Be accurate but add warmth and humor. Only report fridge counts belonging to this player.");

        // Safety cap to prevent exceeding LLM token limits.
        const int maxContextLength = 2000;
        if (sb.Length > maxContextLength)
            sb.Length = maxContextLength;

        return sb.ToString();
    }

    /// <summary>
    /// Attempts to get a LLM response, falling back to template on failure.
    /// </summary>
    private async Task RespondWithLlmAsync(EntityUid npc, string playerMessage, string context, string fallback)
    {
        // Throttle concurrent LLM requests. If at capacity, fall back to template.
        if (!await _llmSemaphore.WaitAsync(TimeSpan.Zero))
        {
            Speak(npc, fallback);
            return;
        }

        try
        {
            var llmResponse = await _ollama.GenerateResponseAsync(playerMessage, context);
            Speak(npc, llmResponse ?? fallback);
        }
        finally
        {
            _llmSemaphore.Release();
        }
    }

    private string HandleGrow(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, List<string>? plantNames)
    {
        if (plantNames == null || plantNames.Count == 0)
            return "What would you like me to grow? Try saying something like 'grow wheat'.";

        var speakerName = Identity.Name(speaker, EntityManager);
        var created = new List<string>();
        var unknown = new List<string>();
        var skipped = new List<string>();

        foreach (var plantName in plantNames)
        {
            if (!comp.PlantNameMap.TryGetValue(plantName, out var seedProtoId))
            {
                unknown.Add(plantName);
                continue;
            }

            // Prevent duplicate orders: skip if player already has an active order for this crop.
            var hasActive = comp.Orders.Any(o =>
                o.Requester == speaker &&
                o.PlantName == plantName &&
                o.Status != OrderStatus.Complete);

            if (hasActive)
            {
                skipped.Add(plantName);
                continue;
            }

            var packetProto = comp.SeedPacketMap[seedProtoId];

            var order = new GardenerOrder
            {
                Requester = speaker,
                RequesterName = speakerName,
                SeedPrototypeId = seedProtoId,
                PacketPrototype = packetProto,
                PlantName = plantName,
                Status = OrderStatus.Pending,
            };

            comp.Orders.Add(order);
            created.Add(plantName);
        }

        if (created.Count == 0 && skipped.Count > 0)
            return $"You already have {string.Join(", ", skipped)} in progress, {speakerName}!";

        if (created.Count == 0 && unknown.Count > 0)
            return $"I don't know how to grow {string.Join(", ", unknown)}. Ask me what's available!";

        var plantList = string.Join(", ", created);
        var response = created.Count == 1
            ? $"Sure thing! I'll get some {created[0]} started for you, {speakerName}."
            : $"Sure thing! I'll grow {plantList} for you, {speakerName}.";

        if (skipped.Count > 0)
            response += $" You already have {string.Join(", ", skipped)} in progress.";

        if (unknown.Count > 0)
            response += $" I don't know what {string.Join(", ", unknown)} is though.";

        // If the requester is an NPC (e.g., chef), send confirmation back via ListenEvent.
        if (created.Count > 0 && HasComp<HTNComponent>(speaker))
        {
            var confirmEvent = new ListenEvent(response, npc);
            RaiseLocalEvent(speaker, confirmEvent);
        }

        return response;
    }

    private string HandleStatus(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, string? plantName)
    {
        var orders = FindOrders(comp, speaker, plantName);

        if (orders.Count == 0)
            return "You don't have any active orders with me.";

        // Report all matching orders.
        if (orders.Count == 1)
        {
            var order = orders[0];
            return $"Your {order.PlantName}: {GetStatusText(order)}.";
        }

        var statusParts = orders.Select(o => $"{o.PlantName}: {GetStatusText(o)}");
        return $"Your orders — {string.Join(". ", statusParts)}.";
    }

    private static string GetStatusText(GardenerOrder order)
    {
        return order.Status switch
        {
            OrderStatus.Pending => "I haven't planted it yet, but I'm on it",
            OrderStatus.Growing => "it's growing nicely",
            OrderStatus.ReadyToHarvest => "it's ready to harvest! I'll get it soon",
            OrderStatus.Harvested => "just harvested, storing it now",
            OrderStatus.InFridge => "it's in the smart fridge, ready for pickup",
            OrderStatus.DeliveryRequested => "I'm on my way to get it for you",
            _ => "it's done"
        };
    }

    private string HandleDeliver(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, string? plantName, int quantity)
    {
        // First check InFridge orders (normal flow).
        var inFridgeOrders = FindOrders(comp, speaker, plantName, OrderStatus.InFridge);

        if (inFridgeOrders.Count > 0)
        {
            // Check fridge stock for quantity requests > 1.
            if (quantity > 1)
            {
                var available = CountProduceInFridge(npc, speaker, plantName);
                if (available < quantity)
                {
                    return available > 0
                        ? $"I only have {available} {plantName ?? "produce"} in the fridge right now. You asked for {quantity}. There should be more later!"
                        : $"Your {plantName ?? "produce"} is still growing, I'll let you know when it's ready.";
                }
            }

            foreach (var order in inFridgeOrders)
            {
                order.Status = OrderStatus.DeliveryRequested;
                order.RequestedQuantity = quantity;
                order.DeliveredCount = 0;
            }

            var name = inFridgeOrders[0].PlantName;
            return quantity > 1
                ? $"Coming right up! I'll bring you {quantity} {name}."
                : $"Coming right up! I'll grab your {name} from the fridge.";
        }

        // Check Growing orders for persistent plants — they may have produce in fridge.
        var growingOrders = FindOrders(comp, speaker, plantName, OrderStatus.Growing);
        if (growingOrders.Count > 0)
        {
            var available = CountProduceInFridge(npc, speaker, plantName);
            if (available > 0)
            {
                if (quantity > 1 && available < quantity)
                {
                    return $"I only have {available} {plantName ?? "produce"} in the fridge right now. You asked for {quantity}. There should be more later!";
                }

                foreach (var order in growingOrders)
                {
                    order.Status = OrderStatus.DeliveryRequested;
                    order.RequestedQuantity = quantity;
                    order.DeliveredCount = 0;
                }

                var name = growingOrders[0].PlantName;
                return quantity > 1
                    ? $"Coming right up! I'll bring you {quantity} {name}."
                    : $"Coming right up! I'll grab your {name} from the fridge.";
            }

            return $"Your {growingOrders[0].PlantName} is still growing. I'll let you know when it's ready.";
        }

        // Check other statuses.
        var anyOrders = FindOrders(comp, speaker, plantName);
        if (anyOrders.Count > 0)
        {
            var order = anyOrders[0];
            return order.Status switch
            {
                OrderStatus.Pending => "I haven't planted it yet. Hang tight!",
                OrderStatus.ReadyToHarvest => "Almost! I just need to harvest it first.",
                OrderStatus.Harvested => "Just harvested it! I'm storing it now.",
                OrderStatus.DeliveryRequested => "I'm already on my way with it!",
                _ => "I don't have that ready right now."
            };
        }

        return "You don't have anything ready for pickup.";
    }

    private string HandleSpeedUp(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, string? plantName)
    {
        // Find Growing or TendingRequested orders for this player.
        var growingOrders = FindOrders(comp, speaker, plantName, OrderStatus.Growing);
        var tendingOrders = FindOrders(comp, speaker, plantName, OrderStatus.TendingRequested);

        // Already tending?
        if (tendingOrders.Count > 0)
            return "I'm already on my way to tend it!";

        if (growingOrders.Count == 0)
        {
            // Check if there's a harvest-ready order.
            var readyOrders = FindOrders(comp, speaker, plantName, OrderStatus.ReadyToHarvest);
            if (readyOrders.Count > 0)
                return $"Your {readyOrders[0].PlantName} is already ready to harvest!";

            return "You don't have anything growing right now.";
        }

        // Find the first Growing order (matching plant name if given).
        var order = growingOrders[0];

        // Check harvest-ready (in case Update() hasn't caught it yet).
        if (order.TrayEntity != null &&
            EntityManager.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph) &&
            ph.Harvest)
        {
            return $"Your {order.PlantName} is already ready to harvest!";
        }

        // Check per-tray tend cooldown.
        if (order.TrayEntity != null &&
            comp.TrayTendCooldowns.TryGetValue(order.TrayEntity.Value, out var nextTend) &&
            _timing.CurTime < nextTend)
        {
            return $"I just tended your {order.PlantName}, give it a moment to grow.";
        }

        order.Status = OrderStatus.TendingRequested;
        return $"I'll give your {order.PlantName} some extra care!";
    }

    private string HandleCancel(EntityUid npc, GardenerConversationComponent comp, EntityUid speaker, string? plantName)
    {
        var orders = FindOrders(comp, speaker, plantName);

        if (orders.Count == 0)
            return "You don't have any orders to cancel.";

        foreach (var order in orders)
        {
            comp.Orders.Remove(order);
        }

        return "No problem, I've cancelled your order.";
    }

    private string HandleList(EntityUid npc, GardenerConversationComponent comp)
    {
        if (comp.PlantNameMap.Count == 0)
            return "I don't have any seeds available right now.";

        var plants = comp.PlantNameMap.Keys.Take(10);
        var plantList = string.Join(", ", plants);
        return $"I can grow: {plantList}, and more! Just tell me what you need.";
    }

    /// <summary>
    /// Find orders matching the given player and optional plant name / status filter.
    /// </summary>
    public List<GardenerOrder> FindOrders(
        GardenerConversationComponent comp,
        EntityUid speaker,
        string? plantName = null,
        OrderStatus? statusFilter = null)
    {
        var results = new List<GardenerOrder>();
        foreach (var order in comp.Orders)
        {
            if (order.Requester != speaker)
                continue;
            if (plantName != null && order.PlantName != plantName)
                continue;
            if (statusFilter != null && order.Status != statusFilter)
                continue;
            results.Add(order);
        }
        return results;
    }

    /// <summary>
    /// Counts produce in all nearby SmartFridges matching the given owner.
    /// Scans all SmartFridges within range using EntityLookupSystem.
    /// </summary>
    public int CountProduceInFridge(EntityUid npc, EntityUid owner, string? plantName)
    {
        var xform = EntityManager.GetComponent<TransformComponent>(npc);
        var count = 0;

        var fridges = _lookup.GetEntitiesInRange<SmartFridgeComponent>(xform.Coordinates, 20f);
        foreach (var (fridgeUid, fridgeComp) in fridges)
        {
            if (!_containerSystem.TryGetContainer(fridgeUid, fridgeComp.Container, out var container))
                continue;

            foreach (var item in container.ContainedEntities)
            {
                if (EntityManager.TryGetComponent<ProduceOwnerComponent>(item, out var ownerComp) &&
                    ownerComp.Owner == owner)
                {
                    if (plantName != null &&
                        EntityManager.TryGetComponent<ProduceComponent>(item, out var produce) &&
                        produce.Seed != null &&
                        !produce.Seed.DisplayName.Contains(plantName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Periodic order lifecycle management: clean up completed orders,
    /// detect harvest-ready trays, handle persistent plant death, and notify players.
    /// </summary>
    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<GardenerConversationComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            var cleanedUpPlayers = new HashSet<EntityUid>();

            // Remove completed orders after 30 seconds.
            for (var i = comp.Orders.Count - 1; i >= 0; i--)
            {
                var order = comp.Orders[i];

                if (order.Status == OrderStatus.Complete)
                {
                    comp.Orders.RemoveAt(i);
                    continue;
                }

                // Clean up orphaned orders from disconnected/deleted players.
                if (!EntityManager.EntityExists(order.Requester))
                {
                    if (!cleanedUpPlayers.Contains(order.Requester))
                    {
                        CleanupOrphanedProduce(uid, order.Requester);
                        cleanedUpPlayers.Add(order.Requester);
                    }
                    comp.PlayerCooldowns.Remove(order.Requester);
                    comp.Orders.RemoveAt(i);
                    continue;
                }

                // Auto-detect harvest-ready trays for Growing/TendingRequested orders.
                if (order.Status is OrderStatus.Growing or OrderStatus.TendingRequested &&
                    order.TrayEntity != null &&
                    EntityManager.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph) &&
                    ph.Harvest)
                {
                    order.Status = OrderStatus.ReadyToHarvest;
                }

                // Handle persistent plant death: if a Repeat plant dies while Growing/TendingRequested,
                // reset order to Pending so NPC replants.
                if (order.Status is OrderStatus.Growing or OrderStatus.TendingRequested &&
                    order.TrayEntity != null &&
                    EntityManager.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var phDead) &&
                    phDead.Dead &&
                    phDead.Seed?.HarvestRepeat == HarvestType.Repeat)
                {
                    order.TrayEntity = null;
                    order.Status = OrderStatus.Pending;
                    continue;
                }

                // Reset orders where plant was cleared (dead plant removed, tray now empty).
                if (order.TrayEntity != null &&
                    order.Status is OrderStatus.Growing or OrderStatus.TendingRequested or OrderStatus.ReadyToHarvest &&
                    EntityManager.TryGetComponent<PlantHolderComponent>(order.TrayEntity.Value, out var ph2) &&
                    ph2.Seed == null && !ph2.Dead)
                {
                    order.TrayEntity = null;
                    order.Status = OrderStatus.Pending;
                }

                // Clean up orders with deleted trays.
                if (order.TrayEntity != null && !EntityManager.EntityExists(order.TrayEntity.Value))
                {
                    order.TrayEntity = null;
                    if (order.Status is OrderStatus.Growing or OrderStatus.TendingRequested or OrderStatus.ReadyToHarvest)
                    {
                        order.Status = OrderStatus.Pending;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Removes ProduceOwnerComponent from fridge produce owned by a deleted player,
    /// making the produce unowned rather than deleting it.
    /// </summary>
    private void CleanupOrphanedProduce(EntityUid npc, EntityUid deletedPlayer)
    {
        var xform = EntityManager.GetComponent<TransformComponent>(npc);
        var fridges = _lookup.GetEntitiesInRange<SmartFridgeComponent>(xform.Coordinates, 20f);

        foreach (var (fridgeUid, fridgeComp) in fridges)
        {
            if (!_containerSystem.TryGetContainer(fridgeUid, fridgeComp.Container, out var container))
                continue;

            foreach (var item in container.ContainedEntities)
            {
                if (EntityManager.TryGetComponent<ProduceOwnerComponent>(item, out var ownerComp) &&
                    ownerComp.Owner == deletedPlayer)
                {
                    EntityManager.RemoveComponent<ProduceOwnerComponent>(item);
                }
            }
        }
    }

    /// <summary>
    /// Make the NPC speak a message in local chat.
    /// </summary>
    public void Speak(EntityUid npc, string message)
    {
        _chat.TrySendInGameICMessage(
            npc,
            message,
            InGameICChatType.Speak,
            hideChat: false,
            hideLog: false
        );
    }
}

// ── Intent Parser ───────────────────────────────────────────────

public enum GardenerIntent
{
    Grow,
    Status,
    Deliver,
    SpeedUp,
    Cancel,
    List,
    Greet,
    Unknown
}

public sealed class GardenerIntentResult
{
    public GardenerIntent Intent;

    /// <summary>
    /// All extracted plant names (deduplicated). For single-plant messages, has 1 entry.
    /// </summary>
    public List<string>? PlantNames;

    /// <summary>
    /// First plant name for backward compatibility.
    /// </summary>
    public string? PlantName => PlantNames is { Count: > 0 } ? PlantNames[0] : null;

    /// <summary>
    /// Requested delivery quantity (default 1). Only relevant for Deliver intent.
    /// </summary>
    public int Quantity = 1;
}

/// <summary>
/// Keyword-based intent parser for the Gardener NPC conversation system.
/// Extracts player intent and optional plant name from chat messages.
/// </summary>
public static class GardenerIntentParser
{
    // Intent keywords in priority order (first match wins).
    // Each entry: (intent, keywords that trigger it)
    private static readonly (GardenerIntent Intent, string[] Keywords)[] IntentPatterns =
    {
        (GardenerIntent.Cancel, new[] { "cancel", "stop growing", "nevermind", "never mind", "forget it", "don't bother", "scratch that", "nah forget" }),
        (GardenerIntent.List, new[] { "what can you", "what do you", "available", "menu", "options", "list", "what you got", "whatcha got", "what seeds", "what plants" }),
        (GardenerIntent.Status, new[] { "status", "how is", "how's", "how are", "check on", "check my", "progress", "done yet", "ready yet", "update", "what's up with", "how's the" }),
        (GardenerIntent.Deliver, new[] { "deliver", "give me", "want my", "pick up", "hand over", "get my", "i'll take", "ready",
            "can i have", "bring me", "grab me", "got any", "i want", "hook me up", "pass me", "toss me",
            "fetch", "where's my", "any ready", "gimme", "lemme get", "let me get", "can i get",
            "could i get", "hand me", "i need my", "bring it", "got my" }),
        (GardenerIntent.SpeedUp, new[] { "speed up", "hurry up", "hurry", "tend", "faster", "boost", "come on", "taking forever", "so slow", "any faster" }),
        (GardenerIntent.Grow, new[] { "grow", "plant", "make some", "need", "can you grow", "i'd like", "could you", "start some",
            "get some", "whip up", "make me", "start growing", "i want some", "how about some", "get me some" }),
        (GardenerIntent.Greet, new[] { "hello", "hi ", "hey", "howdy", "good morning", "good evening", "greetings", "sup", "yo ", "what's up", "what's good" }),
    };

    private static readonly Regex QuantityRegex = new(@"\b(\d+)\b", RegexOptions.Compiled);

    public static GardenerIntentResult Parse(string message, IReadOnlySet<string> knownPlants)
    {
        var result = new GardenerIntentResult { Intent = GardenerIntent.Unknown };

        if (string.IsNullOrWhiteSpace(message))
            return result;

        var lower = message.ToLowerInvariant();

        // Match intent by keyword
        foreach (var (intent, keywords) in IntentPatterns)
        {
            foreach (var keyword in keywords)
            {
                if (lower.Contains(keyword))
                {
                    result.Intent = intent;
                    result.PlantNames = ExtractPlantNames(lower, knownPlants);

                    if (intent == GardenerIntent.Deliver)
                        result.Quantity = ExtractQuantity(lower);

                    return result;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Extracts all plant names from a message. Splits on commas and "and",
    /// finds plant names in each segment, deduplicates.
    /// </summary>
    private static List<string>? ExtractPlantNames(string lowerMessage, IReadOnlySet<string> knownPlants)
    {
        var found = new HashSet<string>();

        var segments = lowerMessage
            .Replace(",", " , ")
            .Split(new[] { " and ", " , " }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            var trimmed = segment.Trim();
            string? bestMatch = null;
            foreach (var plant in knownPlants)
            {
                if (trimmed.Contains(plant) && (bestMatch == null || plant.Length > bestMatch.Length))
                    bestMatch = plant;
            }

            if (bestMatch != null)
                found.Add(bestMatch);
        }

        foreach (var plant in knownPlants)
        {
            if (lowerMessage.Contains(plant))
                found.Add(plant);
        }

        return found.Count > 0 ? found.ToList() : null;
    }

    /// <summary>
    /// Extracts a numeric quantity from the message (e.g. "deliver 3 tomatoes" → 3).
    /// Returns 1 if no number found.
    /// </summary>
    private static int ExtractQuantity(string lowerMessage)
    {
        var match = QuantityRegex.Match(lowerMessage);
        if (match.Success && int.TryParse(match.Value, out var qty) && qty > 0)
            return qty;

        return 1;
    }
}
