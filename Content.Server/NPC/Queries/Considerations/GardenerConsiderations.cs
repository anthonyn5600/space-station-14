namespace Content.Server.NPC.Queries.Considerations;

/// <summary>
/// Returns 1f if the target plant holder is ready for harvest.
/// </summary>
public sealed partial class TargetHarvestReadyCon : UtilityConsideration
{
}

/// <summary>
/// Returns 1f if the target plant holder has a seed and its water level is at or below the threshold.
/// </summary>
public sealed partial class TargetNeedsWaterCon : UtilityConsideration
{
    [DataField]
    public float Threshold = 70f;
}

/// <summary>
/// Returns 1f if the target plant holder has a weed level at or above the threshold.
/// </summary>
public sealed partial class TargetNeedsWeedingCon : UtilityConsideration
{
    [DataField]
    public float Threshold = 2f;
}

/// <summary>
/// Returns 1f if the target vending machine matches the specified pack and has available inventory.
/// </summary>
public sealed partial class TargetSeedVendorCon : UtilityConsideration
{
    [DataField]
    public string PackPrototype = "MegaSeedServitorInventory";
}

/// <summary>
/// Returns 1f if the target plant holder has no seed planted and is not dead.
/// </summary>
public sealed partial class TargetTrayEmptyCon : UtilityConsideration
{
}
