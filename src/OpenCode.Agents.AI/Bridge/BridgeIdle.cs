namespace OpenCode.Agents.AI.Bridge;

/// <summary>A session that is about to stop, as the bridge sends it.</summary>
internal sealed record BridgeIdle(string SessionId, IReadOnlyList<SessionIdleBackground> Background);
