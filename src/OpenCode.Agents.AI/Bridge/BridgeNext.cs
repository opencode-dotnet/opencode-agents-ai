namespace OpenCode.Agents.AI.Bridge;

/// <param name="Registration">The run's registration.</param>
/// <param name="Have">The hooks that arrived already. The bridge offers every other open one again, because its delivery got lost.</param>
internal sealed record BridgeNext(string Registration, IReadOnlyCollection<string> Have);
