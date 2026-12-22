namespace OpenCode.Agents.AI.Bridge;

/// <param name="Registration">The run's registration.</param>
/// <param name="Keep">The run could not stop its work, so the bridge refuses the session's tools outside a run with hooks.</param>
internal sealed record BridgeUnregister(string Registration, bool Keep);
