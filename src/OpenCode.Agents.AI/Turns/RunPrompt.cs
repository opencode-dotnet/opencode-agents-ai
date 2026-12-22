namespace OpenCode.Agents.AI.Turns;

/// <summary>The prompt of a run, as the server admitted it.</summary>
internal sealed record RunPrompt(string SessionId, string Id, double AdmittedAt);
