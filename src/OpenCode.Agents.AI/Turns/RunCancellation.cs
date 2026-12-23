using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Stops on the server what a run that does not finish leaves behind.</summary>
/// <param name="client">The client of the run.</param>
/// <param name="prompt">The run's prompt.</param>
/// <param name="logger">Gets what could not be stopped.</param>
/// <param name="limit">Ends the attempts. It is not the caller's token, which is usually cancelled already.</param>
internal sealed class RunCancellation(OpenCodeClient client, RunPrompt prompt, ILogger logger, CancellationToken limit)
{
    /// <summary>A request to stop the work failed, so some of it can go on.</summary>
    public bool Failed { get; private set; }

    /// <param name="delivered">Whether the session is known to have taken the prompt.</param>
    /// <param name="subagents">The sessions of the subagents that the run knows.</param>
    /// <param name="waitForTools">Whether to wait until the session is idle. A tool that stops itself still has a result, which the hooks must see.</param>
    public async Task CancelAsync(bool delivered, IReadOnlyCollection<string> subagents, bool waitForTools = false)
    {
        var session = client.Sessions.GetSessionClient(prompt.SessionId);
        await AttemptAsync(() => session.CancelInboxAsync(prompt.Id, cancellationToken: limit)).ConfigureAwait(false);
        var since = prompt.AdmittedAt;
        if (!delivered)
        {
            // The server answers the same for a delivered prompt, and its message exists only then.
            var stored = await AttemptAsync(() => session.GetMessageAsync(prompt.Id, cancellationToken: limit)).ConfigureAwait(false);
            if (stored is null) { return; }
            // The admission time is not known when the answer to the prompt request was lost.
            if (stored.Message is SessionMessageUser user) { since = Math.Min(since, user.Time.Created); }
        }

        // The turn first, so that it cannot start another job after the list was read.
        await AttemptAsync(() => session.InterruptAsync(cancellationToken: limit)).ConfigureAwait(false);
#pragma warning disable OPENCODE001 // The SDK marks its job list and job cancellation as experimental.
        var listed = await AttemptAsync(() => client.Experimental.ListJobsAsync(
            new ExperimentalJobListRequest { SessionId = prompt.SessionId, Descendants = true }, cancellationToken: limit)).ConfigureAwait(false);
        var jobs = listed?.Jobs.Where(job => job.Time?.Started >= since).ToArray() ?? [];
        var started = jobs.Where(job => job.Status == JobStatus.Running && job is JobSubagent or JobCodeMode or JobImage or JobVideo or JobShell { Persistent: not true });
        // Quiet: a notice of the cancellation would start a new turn. OpenCode announces a subagent that was working all the same.
        await Task.WhenAll(started.Select(job => AttemptAsync(() => client.Experimental.CancelJobAsync(
            job.Id!, new ExperimentalJobCancelRequest { Quiet = true }, cancellationToken: limit)))).ConfigureAwait(false); // These kinds always have an id.
#pragma warning restore OPENCODE001
        // Also of a job that has ended: its subagent works again when its own background work ends.
        HashSet<string> sessions = new(subagents.Concat(jobs.OfType<JobSubagent>().Select(job => job.ChildSessionId)), StringComparer.Ordinal);
        if (sessions.Count == 0 && !waitForTools) { return; }
        sessions.Add(prompt.SessionId);
        if (await StopSessionsAsync(sessions, limit).ConfigureAwait(false)) { await WithdrawReportsAsync(sessions, limit).ConfigureAwait(false); }
    }

    /// <summary>
    /// Interrupts the run's sessions until none is active, and says whether it could find that out. A subagent that works again after
    /// its report has no job any more. And OpenCode reports a subagent that was stopped to its parent and wakes it; the parent is
    /// active before the subagent is not.
    /// </summary>
    private async Task<bool> StopSessionsAsync(HashSet<string> sessions, CancellationToken token)
    {
        HashSet<string> left = new(sessions, StringComparer.Ordinal);
        while (true)
        {
            var response = await AttemptAsync(() => client.Sessions.GetActiveAsync(cancellationToken: token)).ConfigureAwait(false);
            if (response is null) { return false; }
            var active = response.Active.Keys.Where(left.Contains).ToArray();
            if (active.Length == 0) { return true; }
            var interrupted = await Task.WhenAll(active.Select(id => InterruptAsync(id, token))).ConfigureAwait(false);
            var stopping = await WaitForFirstAsync(interrupted.OfType<string>(), token).ConfigureAwait(false);
            // A session that cannot be stopped does not keep the others going.
            left.ExceptWith(active.Except(stopping, StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Waits until one of the sessions is idle, and returns those whose wait did not fail. A wait goes on into the turn that a report
    /// has started meanwhile, so waiting for all of them would let the parent of a stopped subagent work.
    /// </summary>
    private async Task<IEnumerable<string>> WaitForFirstAsync(IEnumerable<string> sessions, CancellationToken token)
    {
        using var round = CancellationTokenSource.CreateLinkedTokenSource(token);
        var waits = sessions.Select(id => WaitAsync(id, round.Token)).ToArray();
        if (waits.Length != 0) { await Task.WhenAny(waits).ConfigureAwait(false); }
        await round.CancelOnWorkerAsync().ConfigureAwait(false);
        var ended = await Task.WhenAll(waits).ConfigureAwait(false);
        return ended.OfType<string>();
    }

    private Task<string?> InterruptAsync(string sessionId, CancellationToken token) => AttemptAsync(async () =>
    {
        await client.Sessions.GetSessionClient(sessionId).InterruptAsync(cancellationToken: token).ConfigureAwait(false);
        return sessionId;
    }, sessionId);

    private Task<string?> WaitAsync(string sessionId, CancellationToken round) => AttemptAsync(async () =>
    {
        try
        {
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
            await client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: round).ConfigureAwait(false);
#pragma warning restore OPENCODE001
            return sessionId;
        }
        catch (OperationCanceledException) when (round.IsCancellationRequested)
        {
            // Another session was idle first. When the time is up instead, the next request reports it.
            return sessionId;
        }
    }, sessionId);

    /// <summary>A report of a stopped subagent that no turn took would get an answer of its own before the session's next prompt.</summary>
    private Task WithdrawReportsAsync(HashSet<string> sessions, CancellationToken token) => Task.WhenAll(sessions.Select(async id =>
    {
        var session = client.Sessions.GetSessionClient(id);
        var queued = await AttemptAsync(() => session.ListInboxAsync(cancellationToken: token), id).ConfigureAwait(false);
        foreach (var report in queued?.Inbox.OfType<SessionInboxSynthetic>().Where(item => BackgroundNotice.IsStoppedSubagent(item, sessions)) ?? [])
        {
            await AttemptAsync(() => session.CancelInboxAsync(report.Id, cancellationToken: token), id).ConfigureAwait(false);
        }
    }));

    private async Task<T?> AttemptAsync<T>(Func<Task<T>> step, string? sessionId = null) where T : class
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
        {
            // The caller already gets the reason why the run stopped, and the next steps still run. What does not exist needs no stop.
            if (error is not OpenCodeApiException { Status: 404 })
            {
                Failed = true;
                logger.StopFailed(error, sessionId ?? prompt.SessionId);
            }

            return null;
        }
    }
}
