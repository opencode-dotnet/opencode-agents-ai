using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Runs;

/// <summary>What one turn has beside the messages. It comes again when the first one has ended without the answer.</summary>
internal sealed record TurnSetup(AgentTools Tools, RunSettings Settings, bool Again = false);
