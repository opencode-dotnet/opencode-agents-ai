namespace OpenCode.Agents.AI.Bridge;

/// <param name="Taken">The applications' providers that the bridge does not use in this directory, because it has one of that ID already.</param>
/// <param name="Forbidden">Those that the server's policy has removed.</param>
internal sealed record BridgeHello(IReadOnlyList<string> Taken, IReadOnlyList<string> Forbidden);
