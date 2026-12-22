using Microsoft.Agents.AI;

namespace OpenCode.Agents.AI.Turns;

/// <summary>
/// What the stored messages say about the run. <c>Open</c> means that a turn of the response has not ended,
/// <c>Ended</c> counts those that have, and <c>OriginalFailed</c> means that the prompt's own turn failed.
/// </summary>
internal sealed record TurnRefreshResult(
    bool Delivered, bool Open, double OpenedAt, int Ended, bool OriginalFailed,
    IReadOnlyList<AgentResponseUpdate> Updates, Exception? Failure);
