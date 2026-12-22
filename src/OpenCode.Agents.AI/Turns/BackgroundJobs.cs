using System.Threading.Channels;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Hands out the run's events until no work that its prompt started is left.</summary>
internal sealed class BackgroundJobs(OpenCodeClient client, string sessionId, double admittedAt, PermissionResponder permissions,
    CancellationToken cancellationToken) : IAsyncDisposable
{
    internal const string StreamEndedMessage = "The event stream ended before the run finished.";

    private readonly HashSet<string> _remembered = new(StringComparer.Ordinal) { sessionId };
    private readonly List<string> _sessions = [sessionId];
    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    private Task? _idle;
    private Task<bool>? _ready;
    private bool _due;
    private bool _quiet;

    /// <summary>Asks for a check, because work of this run may have ended.</summary>
    public void RequestCheck()
    {
        _due = true;
        _quiet = false;
    }

    /// <summary>Asks for a check when the session whose turn ended belongs to this run.</summary>
    public async ValueTask ObserveEndAsync(string endedSessionId)
    {
        if (_remembered.Contains(endedSessionId) || await permissions.OwnsAsync(endedSessionId, cancellationToken).ConfigureAwait(false))
        {
            RequestCheck();
        }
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
                if (_quiet) { return null; }
                if (_due && _idle is null)
                {
                    _due = false;
                    _idle = WaitForRootAsync();
                }
                if (_idle is { IsCompleted: true })
                {
                    await _idle.ConfigureAwait(false);
                    _idle = null;
                    // A turn that ended since the wait began can still have its job listed, so it gets one more check.
                    _quiet = !await HasPendingAsync(_lifetime.Token).ConfigureAwait(false) && !_due;
                    continue;
                }

                _ready ??= events.WaitToReadAsync(_lifetime.Token).AsTask();
                await Task.WhenAny(_ready, _idle ?? _ready).ConfigureAwait(false);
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
        // Whatever stopped the run is already on its way to the caller; these waits only have to end.
        await Task.WhenAny(Task.WhenAll(_idle ?? Task.CompletedTask, _ready ?? Task.CompletedTask)).ConfigureAwait(false);
        _lifetime.Dispose();
    }

    private async Task WaitForRootAsync()
    {
#pragma warning disable OPENCODE001 // This SDK wait observes root idleness, not descendant completion.
        await client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: _lifetime.Token).ConfigureAwait(false);
#pragma warning restore OPENCODE001
    }

    public async ValueTask<bool> HasPendingAsync(CancellationToken token)
    {
        var pending = false;
#pragma warning disable OPENCODE001 // The pinned SDK exposes background selection only through its experimental API.
        var response = await client.Experimental.ListJobsAsync(new ExperimentalJobListRequest
        {
            SessionId = sessionId,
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
            if (time.Started < admittedAt || job is JobShell { Persistent: true })
            {
                continue;
            }

            pending = true;
            Remember(owner);
            if (job is JobSubagent subagent)
            {
                Remember(subagent.ChildSessionId);
            }
        }
        if (pending)
        {
            return true;
        }

        foreach (var id in _sessions)
        {
            var inbox = await client.Sessions.GetSessionClient(id).ListInboxAsync(cancellationToken: token).ConfigureAwait(false);
            if (inbox.Inbox.Count != 0)
            {
                return true;
            }
        }

        var active = await client.Sessions.GetActiveAsync(cancellationToken: token).ConfigureAwait(false);
        foreach (var id in active.Active.Keys)
        {
            if (await permissions.OwnsAsync(id, token).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    private void Remember(string id)
    {
        if (_remembered.Add(id))
        {
            _sessions.Add(id);
        }
    }
}
