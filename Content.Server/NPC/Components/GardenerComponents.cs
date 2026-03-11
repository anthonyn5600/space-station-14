using Robust.Shared.Timing;

namespace Content.Server.NPC.Components;

/// <summary>
/// Marker component placed in the botany area to define the gardener NPC's work zone.
/// The gardener will only manage trays within range of a BotanyZoneMarker entity.
/// </summary>
[RegisterComponent]
public sealed partial class BotanyZoneMarkerComponent : Component
{
    /// <summary>
    /// Radius in tiles that this marker covers.
    /// </summary>
    [DataField]
    public float Radius = 15f;
}

/// <summary>
/// Tags produce entities with the player who requested the order.
/// Added by CollectProduceInBagOperator at harvest time.
/// </summary>
[RegisterComponent]
public sealed partial class ProduceOwnerComponent : Component
{
    [ViewVariables]
    public EntityUid Owner;
}

/// <summary>
/// Tracks gardener NPC conversation state and active plant orders.
/// </summary>
[RegisterComponent]
public sealed partial class GardenerConversationComponent : Component
{
    /// <summary>
    /// Active plant orders from players.
    /// </summary>
    [ViewVariables]
    public List<GardenerOrder> Orders = new();

    /// <summary>
    /// Per-player cooldown to prevent chat spam (EntityUid → next allowed message time).
    /// </summary>
    [ViewVariables]
    public Dictionary<EntityUid, TimeSpan> PlayerCooldowns = new();

    /// <summary>
    /// Seconds between accepting messages from the same player.
    /// </summary>
    [DataField]
    public float CooldownSeconds = 3f;

    /// <summary>
    /// Known plant names mapped to their seed prototype IDs.
    /// Built at startup from IPrototypeManager.
    /// Key: lowercase plant name (e.g. "wheat"), Value: SeedPrototype ID (e.g. "wheat")
    /// </summary>
    [ViewVariables]
    public Dictionary<string, string> PlantNameMap = new();

    /// <summary>
    /// Known plant names mapped to their packet entity prototype IDs.
    /// Key: SeedPrototype ID (e.g. "wheat"), Value: packet entity proto (e.g. "WheatSeeds")
    /// </summary>
    [ViewVariables]
    public Dictionary<string, string> SeedPacketMap = new();

    /// <summary>
    /// Per-tray cooldown for tending (EntityUid → next allowed tend time).
    /// </summary>
    [ViewVariables]
    public Dictionary<EntityUid, TimeSpan> TrayTendCooldowns = new();

    /// <summary>
    /// Seconds between tending the same tray.
    /// </summary>
    [DataField]
    public float TendCooldownSeconds = 10f;

    /// <summary>
    /// How much to boost plant Age per tend action.
    /// </summary>
    [DataField]
    public int TendGrowthAmount = 10;
}

public sealed class GardenerOrder
{
    /// <summary>
    /// The player who requested this order.
    /// </summary>
    public EntityUid Requester;

    /// <summary>
    /// Display name of the requester.
    /// </summary>
    public string RequesterName = "";

    /// <summary>
    /// The seed prototype ID (e.g. "wheat").
    /// </summary>
    public string SeedPrototypeId = "";

    /// <summary>
    /// The seed packet entity prototype ID (e.g. "WheatSeeds").
    /// </summary>
    public string PacketPrototype = "";

    /// <summary>
    /// Display name of the plant for speech (e.g. "wheat").
    /// </summary>
    public string PlantName = "";

    /// <summary>
    /// Current status of the order.
    /// </summary>
    public OrderStatus Status = OrderStatus.Pending;

    /// <summary>
    /// The tray entity this order is planted in (set when status becomes Growing).
    /// </summary>
    public EntityUid? TrayEntity;

    /// <summary>
    /// How many items the player requested for delivery (default 1).
    /// </summary>
    public int RequestedQuantity = 1;

    /// <summary>
    /// How many items have been delivered so far in the current delivery cycle.
    /// </summary>
    public int DeliveredCount;
}

public enum OrderStatus
{
    Pending,
    Growing,
    TendingRequested,
    ReadyToHarvest,
    Harvested,
    InFridge,
    DeliveryRequested,
    Complete
}
