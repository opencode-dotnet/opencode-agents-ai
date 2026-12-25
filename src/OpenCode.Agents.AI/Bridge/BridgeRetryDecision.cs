namespace OpenCode.Agents.AI.Bridge;

/// <summary>The delay is in milliseconds. OpenCode sends none when it does not try again.</summary>
internal sealed record BridgeRetryDecision(bool Retry, double Delay);
