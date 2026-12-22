namespace OpenCode.Agents.AI.Bridge;

/// <param name="Hook">The next hook, or null when none came for a while.</param>
/// <param name="Lost">The bridge does not know the registration any more, so it asks nobody.</param>
internal sealed record BridgeDelivery(BridgeHook? Hook, bool Lost);
