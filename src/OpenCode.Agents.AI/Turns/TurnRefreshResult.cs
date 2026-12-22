using Microsoft.Agents.AI;

namespace OpenCode.Agents.AI.Turns;

/// <summary>What the stored messages say about the run; <c>Open</c> means that a turn of the response has not ended.</summary>
internal sealed record TurnRefreshResult(
    bool Delivered, bool Open, double OpenedAt, bool OriginalEnded,
    IReadOnlyList<AgentResponseUpdate> Updates, Exception? Failure);
