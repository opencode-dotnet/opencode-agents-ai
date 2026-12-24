using System.Threading.Channels;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Hands out the run's events until no work that its prompt started is left.</summary>
internal sealed class BackgroundJobs(OpenCodeClient client, RunPrompt prompt, TimeSpan inboxGrace,
    CancellationToken cancellationToken) : IAsyncDisposable
{
    internal const string StreamEndedMessage = "The event stream ended before the run finished.";

    /// <summary>The run's session, and every session that owned or was one of its jobs.</summary>
    private readonly HashSet<string> _sessions = [with(StringComparer.Ordinal), prompt.SessionId];
    private readonly HashSet<string> _subagents = [with(StringComparer.Ordinal)];
    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    private Task? _idle;
    private Task? _grace;
    private Task<bool>? _ready;
    private bool _delivered;
    private bool _due;
    private bool _quiet;

    internal enum Work { None, Queued, Running }

    /// <summary>The sessions of the subagents that the run's prompt started or continued, also after they reported.</summary>
    public IReadOnlyCollection<string> Subagents => _subagents;

    /// <summary>No check runs, is due or has just ended, so only an event can change something.</summary>
    public bool WaitsOnlyForEvents => !_due && !_quiet && _idle is null && _grace is null;

    /// <summary>Asks for a check, because work of this run may have ended.</summary>
    public void RequestCheck()
    {
        _due = true;
        KeepWaiting();
    }

    /// <summary>Drops what the last check found, because work has started since.</summary>
    public void KeepWaiting()
    {
        _quiet = false;
        _grace = null;
    }

    /// <summary>The session took the prompt; the jobs that it had before belong to earlier turns.</summary>
    public void FollowJobs() => _delivered = true;

    /// <summary>Learns from a job's event what no later check can find out.</summary>
    /// <param name="job">The job of any session on the server.</param>
    /// <param name="turnIsOpen">Whether the session's turn still runs; its own end starts the check then.</param>
    public void ObserveJob(IJobInfo job, bool turnIsOpen)
    {
        if (job.SessionId is not { } owner || !_sessions.Contains(owner)) { return; }
        // A subagent that has reported works again when its own background work ends, and no job names it then.
        if (job is JobSubagent subagent && subagent.Time.Started >= prompt.AdmittedAt) { Follow(subagent); }
        // A job that was cancelled quietly sends no notice, so nothing else tells that it is gone.
        if (job.Status == JobStatus.Cancelled && !turnIsOpen) { RequestCheck(); }
    }

    /// <summary>Follows the start or the end of a turn in one of the run's sessions.</summary>
    public void ObserveTurn(string sessionId, bool ended)
    {
        if (!_sessions.Contains(sessionId))
        {
            // The check that is about to run may still find the ended session's job and get to know it too late.
            _due |= ended && _idle is not null;
            return;
        }
        if (ended) { RequestCheck(); }
        else { KeepWaiting(); }
    }

    /// <summary>Returns the next event, or null when a check found nothing left and no event is waiting.</summary>
    public async ValueTask<IEvent?> NextAsync(ChannelReader<IEvent> events)
    {
        try
        {
            while (true)
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                if (events.TryRead(out var current)) { return current; }
                if (_quiet || _grace is { Status: TaskStatus.RanToCompletion }) { return null; }
                if (_due && _idle is null)
                {
                    _due = false;
                    _idle = WaitForRootAsync();
                }
                if (_idle is { IsCompleted: true })
                {
                    await _idle.ConfigureAwait(false);
                    _idle = null;
                    var left = await FindWorkAsync(_lifetime.Token).ConfigureAwait(false);
                    // A turn that ended since the wait began can still have its job listed, so it gets one more check.
                    if (_due) { continue; }
                    _quiet = left == Work.None;
                    // A queued item starts its turn within moments; one that was queued without a wake never does.
                    if (left == Work.Queued) { _grace = Task.Delay(inboxGrace, _lifetime.Token); }
                    continue;
                }

                _ready ??= events.WaitToReadAsync(_lifetime.Token).AsTask();
                await Task.WhenAny(_ready, _idle ?? _ready, _grace ?? _ready).ConfigureAwait(false);
                if (_ready.IsCompleted)
                {
                    if (!await _ready.ConfigureAwait(false)) { throw new InvalidOperationException(StreamEndedMessage); }
                    _ready = null;
                }
            }
        }
        catch (OperationCanceledException error) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(error.Message, error, cancellationToken);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _lifetime.CancelOnWorkerAsync().ConfigureAwait(false);
        var waits = Task.WhenAll(_idle ?? Task.CompletedTask, _ready ?? Task.CompletedTask);
        // Whatever stopped the run is already on its way to the caller; these waits only have to end.
        await Task.WhenAny(waits).ConfigureAwait(false);
        _ = waits.Exception;
        _lifetime.Dispose();
    }

    private async Task WaitForRootAsync()
    {
#pragma warning disable OPENCODE001 // This SDK wait observes root idleness, not descendant completion.
        await client.Experimental.WaitForSessionAsync(prompt.SessionId, cancellationToken: _lifetime.Token).ConfigureAwait(false);
#pragma warning restore OPENCODE001
    }

    /// <summary>Work moves from a job to an inbox to a turn, so reading in this order cannot miss it.</summary>
    public async ValueTask<Work> FindWorkAsync(CancellationToken token)
    {
        var jobs = _delivered ? await FindJobAsync(token).ConfigureAwait(false) : Work.None;
        if (jobs == Work.Running) { return Work.Running; }

        var queued = jobs == Work.Queued;
        foreach (var id in _sessions)
        {
            var inbox = await client.Sessions.GetSessionClient(id).ListInboxAsync(cancellationToken: token).ConfigureAwait(false);
            queued |= inbox.Inbox.Count != 0;
        }

        // Only the run's own sessions: an older subagent can itself be waiting for this run.
        var active = await client.Sessions.GetActiveAsync(cancellationToken: token).ConfigureAwait(false);
        if (active.Active.Keys.Any(_sessions.Contains)) { return Work.Running; }
        return queued ? Work.Queued : Work.None;
    }

    private async ValueTask<Work> FindJobAsync(CancellationToken token)
    {
        var left = Work.None;
#pragma warning disable OPENCODE001 // The pinned SDK exposes background selection only through its experimental API.
        var response = await client.Experimental.ListJobsAsync(new ExperimentalJobListRequest
        {
            SessionId = prompt.SessionId,
            Descendants = true,
        }, cancellationToken: token).ConfigureAwait(false);
        foreach (var job in response.Jobs)
#pragma warning restore OPENCODE001
        {
            if (job.Time is not { } time || job.SessionId is not { } owner)
            {
                throw new InvalidOperationException($"Background job kind '{job.Kind}' does not expose the session and start time needed to determine completion.");
            }

            // A persistent shell is meant to outlive the turn, and the session's next turn may need it.
            if (time.Started < prompt.AdmittedAt || job is JobShell { Persistent: true }) { continue; }

            // The notice of a cancelled job comes within moments, or never when the cancellation was quiet.
            if (job.Status != JobStatus.Cancelled) { left = Work.Running; }
            else if (left == Work.None) { left = Work.Queued; }
            _sessions.Add(owner);
            if (job is JobSubagent subagent) { Follow(subagent); }
        }
        return left;
    }

    private void Follow(JobSubagent job)
    {
        _sessions.Add(job.ChildSessionId);
        _subagents.Add(job.ChildSessionId);
    }
}
