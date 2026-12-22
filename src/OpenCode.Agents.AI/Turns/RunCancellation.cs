using Microsoft.Extensions.Logging;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Stops on the server what a run that does not finish leaves behind.</summary>
internal sealed class RunCancellation(OpenCodeClient client, RunPrompt prompt, TimeSpan stopLimit, ILogger logger)
{
    /// <param name="delivered">Whether the session is known to have taken the prompt.</param>
    /// <param name="subagents">The sessions of the subagents that the run knows.</param>
    public async Task CancelAsync(bool delivered, IReadOnlyCollection<string> subagents)
    {
        // Not the caller's token, which is usually cancelled already.
        using var limit = new CancellationTokenSource(stopLimit);
        var token = limit.Token;
        var session = client.Sessions.GetSessionClient(prompt.SessionId);
        await AttemptAsync(() => session.CancelInboxAsync(prompt.Id, cancellationToken: token)).ConfigureAwait(false);
        var since = prompt.AdmittedAt;
        if (!delivered)
        {
            // The server answers the same for a delivered prompt, and its message exists only then.
            var stored = await AttemptAsync(() => session.GetMessageAsync(prompt.Id, cancellationToken: token)).ConfigureAwait(false);
            if (stored is null) { return; }
            // The admission time is not known when the answer to the prompt request was lost.
            if (stored.Message is SessionMessageUser user) { since = Math.Min(since, user.Time.Created); }
        }

        // The turn first, so that it cannot start another job after the list was read.
        await AttemptAsync(() => session.InterruptAsync(cancellationToken: token)).ConfigureAwait(false);
#pragma warning disable OPENCODE001 // The SDK marks its job list and job cancellation as experimental.
        var listed = await AttemptAsync(() => client.Experimental.ListJobsAsync(
            new ExperimentalJobListRequest { SessionId = prompt.SessionId, Descendants = true }, cancellationToken: token)).ConfigureAwait(false);
        var started = listed?.Jobs.Where(job => job.Time?.Started >= since
            && job.Status == JobStatus.Running && job is JobSubagent or JobCodeMode or JobShell { Persistent: not true }).ToArray() ?? [];
        // Quiet: a notice of the cancellation would start a new turn. OpenCode announces a subagent that was working all the same.
        await Task.WhenAll(started.Select(job => AttemptAsync(() => client.Experimental.CancelJobAsync(
            job.Id!, new ExperimentalJobCancelRequest { Quiet = true }, cancellationToken: token)))).ConfigureAwait(false); // These kinds always have an id.
#pragma warning restore OPENCODE001
        HashSet<string> sessions = new(subagents.Concat(started.OfType<JobSubagent>().Select(job => job.ChildSessionId)), StringComparer.Ordinal);
        if (sessions.Count == 0) { return; }
        sessions.Add(prompt.SessionId);
        await StopSessionsAsync(sessions, token).ConfigureAwait(false);
    }

    /// <summary>
    /// Interrupts the run's sessions until none is active. A subagent that works again after its report has no job any more. And
    /// OpenCode reports a subagent that was stopped to its parent and wakes it; the parent is active before the subagent is not.
    /// </summary>
    private async Task StopSessionsAsync(HashSet<string> sessions, CancellationToken token)
    {
        while (true)
        {
            var response = await AttemptAsync(() => client.Sessions.GetActiveAsync(cancellationToken: token)).ConfigureAwait(false);
            var active = response?.Active.Keys.Where(sessions.Contains).ToArray() ?? [];
            if (active.Length == 0) { return; }
            var stopped = await Task.WhenAll(active.Select(id => InterruptAsync(id, token))).ConfigureAwait(false);
            if (!stopped.All(done => done)) { return; }
        }
    }

    private async Task<bool> InterruptAsync(string sessionId, CancellationToken token)
    {
        var interrupt = await AttemptAsync(() => client.Sessions.GetSessionClient(sessionId).InterruptAsync(cancellationToken: token)).ConfigureAwait(false);
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
        var wait = await AttemptAsync(() => client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: token)).ConfigureAwait(false);
#pragma warning restore OPENCODE001
        return interrupt is not null && wait is not null;
    }

    private async Task<T?> AttemptAsync<T>(Func<Task<T>> step) where T : class
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
        {
            // The caller already gets the reason why the run stopped, and the next steps still run. What does not exist needs no stop.
            if (error is not OpenCodeApiException { Status: 404 }) { logger.StopFailed(error, prompt.SessionId); }
            return null;
        }
    }
}
