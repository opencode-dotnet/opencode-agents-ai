using Microsoft.Agents.AI;

namespace OpenCode.Agents.AI.Turns;

/// <summary>
/// What the stored messages say about the run. <c>Open</c> means that a turn of the response has not ended,
/// <c>Ended</c> counts those that have, <c>Taken</c> has the IDs of the prompt and the notices that the session took,
/// and <c>OriginalFailed</c> means that the prompt's own turn failed.
/// </summary>
internal sealed record TurnRefreshResult(
    bool Delivered, bool Open, double OpenedAt, int Ended, IReadOnlyCollection<string> Taken, bool OriginalFailed,
    IReadOnlyList<AgentResponseUpdate> Updates, Exception? Failure)
{
    /// <summary>The notices that wait in the session's inbox; the event that announced one can be lost.</summary>
    public IReadOnlyCollection<string> Queued { get; init; } = [];

    /// <summary>Where the session is. Only a refresh asks for it.</summary>
    public string Directory { get; init; } = "";
}
