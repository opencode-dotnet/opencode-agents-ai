using Microsoft.Agents.AI;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Telemetry;
using OpenCode.Sdk;
using AgentResponse = Microsoft.Agents.AI.AgentResponse;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Finds out what has become of a run that nobody waited for. OpenCode keeps its messages and its questions.</summary>
internal sealed class BackgroundAnswer(OpenCodeClient client, RunPrompt prompt, TurnRefresh refresh, BackgroundJobs jobs, RunTags tags, ILogger logger)
{
    internal const string DiedMessage =
        "OpenCode was started again and does not go on with this task. The work has stopped, and the rest of its answer is lost. The files that it has changed stay changed, and the conversation is still there, so a new run in the same session can go on.";

    /// <summary>The answer so far, with the token for the next look. The usage comes with the whole answer, so that nobody counts it twice.</summary>
    public static AgentResponse SoFar(RunPrompt prompt, string agentId, IEnumerable<AgentResponseUpdate> updates)
    {
        var response = updates.ToAgentResponse();
        (response.AgentId, response.ResponseId, response.Usage) = (agentId, prompt.Id, null);
#pragma warning disable MEAI001 // The framework marks its continuation tokens as experimental.
        response.ContinuationToken = BackgroundToken.For(prompt);
#pragma warning restore MEAI001
        return response;
    }

    /// <summary>Gives waiting questions to the application, and returns the whole answer or the one so far.</summary>
    /// <exception cref="InvalidOperationException">The work has failed, or it died with the server.</exception>
    public async Task<AgentResponse> ReadAsync(string agentId, CancellationToken cancellationToken)
    {
        var updates = new List<AgentResponseUpdate>();
        var (hasReadAgain, died) = (false, false);
        while (true)
        {
            var stored = await refresh.RefreshAsync(cancellationToken).ConfigureAwait(false);
            updates.AddRange(stored.Updates);
            var isOpen = stored.Open || !stored.Delivered;
            var failure = stored.OriginalFailed || !stored.Delivered ? stored.Failure : null;
            if (isOpen && died) { failure ??= new InvalidOperationException(DiedMessage); }
            if (failure is not null)
            {
                // A prompt that still waits would start the work later, and nobody would expect that.
                if (!stored.Delivered) { await new RunCancellation(client, prompt, logger, cancellationToken).CancelAsync(delivered: false, []).ConfigureAwait(false); }
                throw failure;
            }

            if (!isOpen && await jobs.HaveEndedAsync().ConfigureAwait(false))
            {
                // The answer to a job's notice can have come since.
                var rest = await refresh.ReadAsync(cancellationToken).ConfigureAwait(false);
                updates.AddRange(rest.Updates);
                if (rest.Open || rest.Ended != stored.Ended) { continue; }
                if (rest.Failure is not null) { throw rest.Failure; }
                foreach (var update in updates)
                {
                    if (update.AdditionalProperties?.TryGetValue(TurnEventMapper.CostKey, out double cost) is true) { tags.StepCost(cost); }
                }

                return updates.ToAgentResponse();
            }

            if (await jobs.HaveActiveSessionAsync().ConfigureAwait(false)) { return SoFar(prompt, agentId, updates); }
            // The turn can have ended since the messages were read, and the search takes seconds.
            if (hasReadAgain)
            {
                if (await jobs.AreAliveAsync(isOpen).ConfigureAwait(false)) { return SoFar(prompt, agentId, updates); }
                died = isOpen;
            }

            hasReadAgain = true;
        }
    }
}
