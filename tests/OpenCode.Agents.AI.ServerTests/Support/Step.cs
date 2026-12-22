namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>A tool call that the model makes.</summary>
internal sealed record Step(string Tool, object Input);
