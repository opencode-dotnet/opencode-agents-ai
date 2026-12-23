namespace OpenCode.Agents.AI.Bridge;

/// <param name="Different">Nothing was registered: another run uses this provider with other models or another package.</param>
internal sealed record BridgeRegistered(string? Different);
