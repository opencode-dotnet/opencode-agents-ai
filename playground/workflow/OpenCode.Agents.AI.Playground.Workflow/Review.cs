namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>What the reviewer returns, as an object.</summary>
internal sealed record Review(bool Approved, IReadOnlyList<string> Remarks);
