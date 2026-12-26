using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Runs;

/// <summary>What one turn has beside the messages. It comes again when the first one has ended without the answer.</summary>
internal sealed record TurnSetup(AgentTools Tools, RunSettings Settings, bool Again = false)
{
    /// <summary>Whether the run ends when OpenCode has the prompt. Its only update then has the <see cref="Turns.RunPrompt"/>.</summary>
    public bool OnlySends { get; init; }
}
