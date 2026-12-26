using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Agents.AI;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Agents.AI.Forms;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Telemetry;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal sealed class TurnReader(RunPrompt prompt, TurnEventMapper mapper, PermissionResponder permissions, FormResponder forms,
    TurnRefresh refresh, BackgroundJobs jobs, SessionOwnership ownership, HookConnection hooks, RunTags tags)
{
    private readonly HashSet<string> _notices = [with(StringComparer.Ordinal)];
    /// <summary>The prompt and the notices that opened a turn or that the stored messages have; their delivery opens no turn again.</summary>
    private readonly HashSet<string> _taken = [with(StringComparer.Ordinal)];
    /// <summary>The update of the current event. Each event writes over it, because an answer has hundreds of them.</summary>
    private readonly AgentResponseUpdate[] _update = new AgentResponseUpdate[1];
    /// <summary>The root session's current turn belongs to the response: the prompt or a job's notice started it.</summary>
    private bool _open;
    /// <summary>When the stored messages opened the turn; events still waiting from before belong to another prompt.</summary>
    private double _openedAt;
    /// <summary>How many turns of the response have ended; the first is the prompt's own.</summary>
    private int _ended;
    /// <summary>The first failure wins; one from before the prompt's delivery counts only while the prompt stays queued.</summary>
    private ExceptionDispatchInfo? _failure;
    private bool _waitsForCaller;

    /// <summary>Whether the model has called something that only the caller can carry out.</summary>
    public Func<bool> HasCallsForCaller { get; init; } = () => false;

    /// <summary>The session took the prompt.</summary>
    public bool Delivered { get; private set; }

    /// <summary>The run ended on the server, so nothing has to be stopped there.</summary>
    public bool Finished { get; private set; }

    public bool Failed => _failure is not null;

    public async IAsyncEnumerable<AgentResponseUpdate> ReadAsync(ChannelReader<IEvent> events,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!Finished && !_waitsForCaller)
        {
            IReadOnlyList<AgentResponseUpdate> updates;
            try
            {
                // Almost every wait of a turn is this one. Without a token, and in this method, it allocates nothing.
                if (jobs.WaitsOnlyForEvents) { _ = await events.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false); }
                updates = await jobs.NextAsync(events).ConfigureAwait(false) is { } current
                    ? await ReadEventAsync(current, cancellationToken).ConfigureAwait(false)
                    : await ReadStoredRestAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException cancelled || cancelled.CancellationToken != cancellationToken)
            {
                _failure ??= ExceptionDispatchInfo.Capture(error);
                break;
            }
            for (var i = 0; i < updates.Count; i++)
            {
                var update = updates[i];
                if (update.AdditionalProperties?.TryGetValue(TurnEventMapper.CostKey, out double cost) is true) { tags.StepCost(cost); }
                yield return update;
            }
        }
        foreach (var closingResult in mapper.CloseOpenCalls()) { yield return closingResult; }
        _failure?.Throw();
    }

    private async ValueTask<IReadOnlyList<AgentResponseUpdate>> ReadEventAsync(IEvent current, CancellationToken cancellationToken)
    {
        switch (current)
        {
            case PermissionAsked asked:
                await permissions.RespondAsync(asked, cancellationToken).ConfigureAwait(false);
                break;
            case FormCreated created:
                await forms.RespondAsync(created.Data.Form, created.Location is { WorkspaceId: null } location ? location.Directory : null, cancellationToken).ConfigureAwait(false);
                break;
            case SessionToolProgress progress when progress.Data.Metadata.ContainsKey("toolCalls"):
                await forms.LookAgainAsync(progress.Data.Id, cancellationToken).ConfigureAwait(false);
                break;
            case FormReplied replied:
                forms.Forget(replied.Data.Id);
                break;
            case FormCancelled cancelled:
                forms.Forget(cancelled.Data.Id);
                break;
            case SessionMoved moved when hooks.IsOpen:
                if (await ownership.OwnsOrFailsAsync(moved.Data.SessionId, cancellationToken).ConfigureAwait(false)) { await hooks.CheckArrivalAsync(moved.Data.Location.Directory, cancellationToken).ConfigureAwait(false); }
                break;
            case { Type: "server.connected" }:
                return await RecoverAsync(current, cancellationToken).ConfigureAwait(false);
        }

        if (current is ExperimentalJobUpdated { Data.Info: { } job } && Delivered) { jobs.ObserveJob(job, _open); }
        var sessionId = GetEventSessionId(current);
        var ends = sessionId is not null && TurnOutcome.EndsTurn(current);
        var updates = sessionId is null || sessionId == prompt.SessionId ? ReadRootEvent(current, ends) : [];
        // While the root turn is open, its own end starts the check. A prompt that still waits needs one only after a failure.
        if (sessionId is not null && !_open && (Delivered || _failure is not null)
            && (ends || current.Type == "session.execution.started"))
        {
            jobs.ObserveTurn(sessionId, ends);
        }
        return updates;
    }

    private AgentResponseUpdate[] ReadRootEvent(IEvent current, bool ends)
    {
        ObserveInbox(current);
        var created = EventOrigin.Of(current).Created;
        if (ends && !Delivered && created >= prompt.AdmittedAt && TurnOutcome.FailureBeforeDelivery(current) is { } stranded)
        {
            _failure ??= ExceptionDispatchInfo.Capture(stranded);
        }
        if (!_open || created < _openedAt) { return []; }
        if (ends && created <= _openedAt)
        {
            // An earlier turn's end or, within the same millisecond, this one's. The stored messages tell once the session is idle.
            jobs.RequestCheck();
            return [];
        }
        if (current is SessionStepStarted stepStarted) { tags.Step(stepStarted.Data.Model); }
        if (ends) { EndTurn(current); }
        // The step's other tools have ended, too. So nothing of them is lost.
        if (current is SessionStepEnded) { _waitsForCaller = HasCallsForCaller(); }
        _update[0] = mapper.Map(current);
        return _update;
    }

    private void ObserveInbox(IEvent current)
    {
        if (current is SessionInboxEnqueued enqueued && BackgroundNotice.Is(enqueued))
        {
            _notices.Add(enqueued.Data.InboxId);
        }
        else if (current is SessionInboxDelivered { Data.InboxId: var inboxId })
        {
            var ours = inboxId == prompt.Id;
            if (ours) { TakeDelivery(); }
            if (!_open && (ours || (Delivered && _notices.Contains(inboxId))) && _taken.Add(inboxId))
            {
                (_open, _openedAt) = (true, 0);
                jobs.KeepWaiting();
            }
        }
        else if (current is SessionInboxCancelled cancelled && cancelled.Data.InboxId == prompt.Id && !Delivered)
        {
            _failure ??= ExceptionDispatchInfo.Capture(TurnOutcome.PromptCancelled());
            Finished = true;
        }
    }

    private void TakeDelivery()
    {
        if (Delivered) { return; }
        Delivered = true;
        _failure = null;
        jobs.FollowJobs();
    }

    private void EndTurn(IEvent terminal)
    {
        if (TurnOutcome.Failure(terminal) is { } failure)
        {
            _failure ??= ExceptionDispatchInfo.Capture(failure);
            // A shutdown ends everything. A failed reply to a job's notice leaves the other jobs running.
            Finished = _ended == 0 || terminal.Type == "session.execution.interrupted";
        }
        _open = false;
        _ended++;
    }

    private async ValueTask<IReadOnlyList<AgentResponseUpdate>> RecoverAsync(IEvent connected, CancellationToken cancellationToken)
    {
        var recovered = await refresh.RefreshAsync(cancellationToken).ConfigureAwait(false);
        // The event of a move can be among those that were missed.
        await hooks.CheckArrivalAsync(recovered.Directory, cancellationToken).ConfigureAwait(false);
        foreach (var subagent in hooks.IsOpen ? jobs.Subagents : [])
        {
            if (await refresh.FindDirectoryAsync(subagent, cancellationToken).ConfigureAwait(false) is { } directory) { await hooks.CheckArrivalAsync(directory, cancellationToken).ConfigureAwait(false); }
        }
        TakeStored(recovered);
        Finished = recovered.OriginalFailed;
        jobs.WatchLife(() => _open || !Delivered);
        // An open turn still runs or waits for a restarted server to resume it, so its own end starts the check.
        if (!_open && (Delivered || _failure is not null)) { jobs.RequestCheck(); }
        return Delivered ? [mapper.Map(connected), .. recovered.Updates] : [];
    }

    private async ValueTask<IReadOnlyList<AgentResponseUpdate>> ReadStoredRestAsync(CancellationToken cancellationToken)
    {
        var known = _ended;
        var stored = await refresh.ReadAsync(cancellationToken).ConfigureAwait(false);
        TakeStored(stored);
        if (!Delivered) { _failure!.Throw(); } // Only a failure starts a check before the delivery.
        // A turn that opened after the check still has to end, and one that also ended may have started a job.
        Finished = stored.OriginalFailed || (!_open && _ended == known);
        if (!_open && !Finished) { jobs.RequestCheck(); }
        return stored.Updates;
    }

    private void TakeStored(TurnRefreshResult stored)
    {
        if (stored.Delivered) { TakeDelivery(); }
        else if (Delivered) { throw new InvalidOperationException("Session error: the admitted prompt is missing from stored messages."); }
        if (stored.Failure is { } failure) { _failure ??= ExceptionDispatchInfo.Capture(failure); }
        _ended = Math.Max(_ended, stored.Ended);
        _taken.UnionWith(stored.Taken);
        _notices.UnionWith(stored.Queued);
        (_open, _openedAt) = (stored.Open, stored.OpenedAt);
        if (_open) { jobs.KeepWaiting(); }
    }

    private static string? GetEventSessionId(IEvent current) => current switch
    {
        ISessionScopedEvent scoped => scoped.SessionId,
        FormCreated created => created.Data.Form.SessionId,
        FormReplied replied => replied.Data.SessionId,
        FormCancelled cancelled => cancelled.Data.SessionId,
        UnknownEvent unknown when unknown.Payload.TryGetProperty("data", out var data)
            && data.ValueKind == JsonValueKind.Object
            && data.TryGetProperty("sessionID", out var id)
            && id.ValueKind == JsonValueKind.String => id.GetString(),
        _ => null,
    };
}
