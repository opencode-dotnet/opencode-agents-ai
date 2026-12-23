namespace OpenCode.Agents.AI.Bridge;

/// <param name="Problems">What the run adds and cannot use in this directory.</param>
internal sealed record BridgeHello(IReadOnlyList<BridgeProblem> Problems);
