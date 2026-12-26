using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Hands out the run's events until no work that its prompt started is left.</summary>
internal sealed class BackgroundJobs(OpenCodeClient client, RunPrompt prompt, TimeSpan inboxGrace, TimeSpan lifeLimit, ILogger logger,
    CancellationToken cancellationToken) : IAsyncDisposable
{
    internal const string StreamEndedMessage = "The event stream ended before the run finished.";
    internal const string TurnDiedMessage = "The OpenCode server was started again and does not go on with this run's turn. The session can continue with a new run.";

    /// <summary>The run's session, and every session that owned or was one of its jobs.</summary>
    private readonly HashSet<string> _sessions = [with(StringComparer.Ordinal), prompt.SessionId];
    private readonly HashSet<string> _subagents = [with(StringComparer.Ordinal)];
    /// <summary>The jobs that died with a server. The next one lists them as running for ever.</summary>
    private readonly HashSet<string> _dead = [with(StringComparer.Ordinal)];
    private const int Looks = 15;
    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    private Task? _idle;
    private Task? _grace;
    private Task<bool>? _ready;
    private Task<(bool Turn, IReadOnlyList<IJobInfo> Jobs)?>? _life;
    /// <summary>The searches that a later reconnect has replaced.</summary>
    private Task _replaced = Task.CompletedTask;
    private Func<bool>? _expectsTurn;
    private bool _delivered;
    private bool _due;
    private bool _quiet;

    internal enum Work { None, Queued, Running }

    /// <summary>The sessions of the subagents that the run's prompt started or continued, also after they reported.</summary>
    public IReadOnlyCollection<string> Subagents => _subagents;

    /// <summary>No check and no search for signs of life runs, is due or has just ended, so only an event can change something.</summary>
    public bool WaitsOnlyForEvents => !_due && !_quiet && _idle is null && _grace is null && _expectsTurn is null;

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

    /// <summary>The connection is back, and the server can have crashed in between. So the run looks which of its work goes on.</summary>
    /// <param name="expectsTurn">Whether the run waits for a turn of its session.</param>
    public void WatchLife(Func<bool> expectsTurn)
    {
        _replaced = Task.WhenAll(_replaced, _life ?? Task.CompletedTask);
        (_expectsTurn, _life) = (expectsTurn, null);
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
                if (_expectsTurn is not null) { _life ??= FindDeadAsync(turn: true, _lifetime.Token); }
                if (_life is { IsCompleted: true })
                {
                    Bury(await _life.ConfigureAwait(false));
                    continue;
                }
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
                await Task.WhenAny(_ready, _idle ?? _ready, _grace ?? _ready, _life ?? (Task)_ready).ConfigureAwait(false);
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
        var waits = Task.WhenAll(_idle ?? Task.CompletedTask, _ready ?? Task.CompletedTask, _life ?? Task.CompletedTask, _replaced);
        // Whatever stopped the run is already on its way to the caller; these waits only have to end.
        await Task.WhenAny(waits).ConfigureAwait(false);
        _ = waits.Exception;
        _lifetime.Dispose();
    }

    /// <summary>Whether nothing of the run is left, for a caller that does not follow the events. The session has ended its turn.</summary>
    public async Task<bool> HaveEndedAsync()
    {
        _delivered = true;
        var left = await FindWorkAsync(_lifetime.Token).ConfigureAwait(false);
        if (left != Work.Queued) { return left == Work.None; }
        await Task.Delay(inboxGrace, _lifetime.Token).ConfigureAwait(false);
        return await FindWorkAsync(_lifetime.Token).ConfigureAwait(false) != Work.Running;
    }

    /// <summary>Whether one of the run's sessions works, for such a caller. A shell can go on without one.</summary>
    public async Task<bool> HaveActiveSessionAsync() =>
        (await client.Sessions.GetActiveAsync(cancellationToken: _lifetime.Token).ConfigureAwait(false)).Active.Keys.Any(_sessions.Contains);

    /// <summary>Searches longer for a sign of life. A job without one does not count from then on.</summary>
    /// <param name="turnIsOpen">Whether the session's turn has not ended.</param>
    public async Task<bool> AreAliveAsync(bool turnIsOpen)
    {
        // A server that refuses the questions has just been started, so nobody knows yet.
        if (await FindDeadAsync(turnIsOpen, _lifetime.Token).ConfigureAwait(false) is not { } dead) { return true; }
        Bury(dead.Jobs);
        return turnIsOpen ? !dead.Turn : dead.Jobs.Count == 0;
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
            if (time.Started < prompt.AdmittedAt || job is JobShell { Persistent: true } || _dead.Contains(job.Id!)) { continue; }

            // The notice of a cancelled job comes within moments, or never when the cancellation was quiet.
            if (job.Status != JobStatus.Cancelled) { left = Work.Running; }
            else if (left == Work.None) { left = Work.Queued; }
            _sessions.Add(owner);
            if (job is JobSubagent subagent) { Follow(subagent); }
        }
        return left;
    }

    /// <summary>
    /// A plain <c>opencode serve</c> that was started again never resumes its work, but lists the jobs as running. A background service
    /// resumes it within about three seconds. So what shows one sign of life within the limit lives.
    /// </summary>
    /// <param name="turn">Whether to look for the session's turn, too.</param>
    /// <param name="token">Ends the search.</param>
    private async Task<(bool Turn, IReadOnlyList<IJobInfo> Jobs)?> FindDeadAsync(bool turn, CancellationToken token)
    {
        try
        {
            // Most runs have ended before the first look.
            var pause = TimeSpan.FromTicks(lifeLimit.Ticks / Looks);
            await Task.Delay(pause, token).ConfigureAwait(false);
            var silent = await ListRunningAsync(token).ConfigureAwait(false);
            for (var look = 0; look < Looks && (turn || silent.Count > 0); look++)
            {
                var active = (await client.Sessions.GetActiveAsync(cancellationToken: token).ConfigureAwait(false)).Active;
                turn &= !active.ContainsKey(prompt.SessionId);
                foreach (var job in silent.ToArray())
                {
                    if (job is JobShell shell ? await IsRunningAsync(shell, token).ConfigureAwait(false) : active.ContainsKey(((JobSubagent)job).ChildSessionId)) { silent.Remove(job); }
                }

                await Task.Delay(pause, token).ConfigureAwait(false);
            }

            // A job that has ended meanwhile was alive.
            var listed = silent.Count == 0 ? [] : await ListRunningAsync(token).ConfigureAwait(false);
            return (turn, silent.FindAll(job => listed.Exists(other => other.Id == job.Id)));
        }
        catch (OpenCodeException)
        {
            // A server that starts refuses requests. The search begins again, because the event stream may be fine and tell nothing more.
            return null;
        }
    }

    /// <summary>The run's jobs that OpenCode lists as running. A script, an image and a video show no sign of life, so nobody can tell.</summary>
    private async Task<List<IJobInfo>> ListRunningAsync(CancellationToken token)
    {
#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        var response = await client.Experimental.ListJobsAsync(new ExperimentalJobListRequest { SessionId = prompt.SessionId, Descendants = true }, cancellationToken: token).ConfigureAwait(false);
#pragma warning restore OPENCODE001
        return [.. response.Jobs.Where(job => job is JobSubagent or JobShell && job.Status == JobStatus.Running && job.Time?.Started >= prompt.AdmittedAt)];
    }

    /// <summary>OpenCode knows a shell only in the directory of its session.</summary>
    private async Task<bool> IsRunningAsync(JobShell job, CancellationToken token)
    {
        var owner = await client.Sessions.GetSessionClient(job.SessionId).GetAsync(cancellationToken: token).ConfigureAwait(false);
        var listed = await client.Shells.ListShellsAsync(new ShellListRequest { Location = new LocationSelector { Directory = owner.Session.Location.Directory } }, cancellationToken: token).ConfigureAwait(false);
        return listed.Shells.Any(shell => shell.Id == job.ShellId);
    }

    private void Bury((bool Turn, IReadOnlyList<IJobInfo> Jobs)? found)
    {
        _life = null;
        if (found is not { } dead) { return; }
        var expectsTurn = _expectsTurn!(); // It started the search.
        _expectsTurn = null;
        if (dead.Turn && expectsTurn) { throw new InvalidOperationException(TurnDiedMessage); }
        Bury(dead.Jobs);
        // The end of an open turn starts the check itself.
        if (dead.Jobs.Count > 0 && !expectsTurn) { RequestCheck(); }
    }

    private void Bury(IReadOnlyList<IJobInfo> dead)
    {
        foreach (var job in dead)
        {
            _dead.Add(job.Id!); // A shell and a subagent have one.
            logger.JobDied(job.Kind, job.Id!);
        }
    }

    private void Follow(JobSubagent job)
    {
        _sessions.Add(job.ChildSessionId);
        _subagents.Add(job.ChildSessionId);
    }
}
