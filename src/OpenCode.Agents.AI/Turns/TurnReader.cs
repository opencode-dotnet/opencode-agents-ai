using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Telemetry;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal sealed class TurnReader(TurnEventMapper mapper, PermissionResponder permissions, TurnRefresh refresh,
    BackgroundJobs jobs, RunCancellation cancellation, string sessionId, string promptId, RunTags tags)
{
    private readonly HashSet<string> _notices = new(StringComparer.Ordinal);
    private bool _delivered;
    /// <summary>The root session's current turn belongs to the response: the prompt or a job's notice started it.</summary>
    private bool _open;
    private bool _originalEnded;
    private bool _ended;
    private ExceptionDispatchInfo? _failure;

    public async IAsyncEnumerable<AgentResponseUpdate> ReadAsync(ChannelReader<IEvent> events,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        while (!_ended)
        {
            IReadOnlyList<AgentResponseUpdate> updates;
            try
            {
                updates = await jobs.NextAsync(events).ConfigureAwait(false) is { } current
                    ? await ReadEventAsync(current, cancellationToken).ConfigureAwait(false)
                    : await ReadStoredRestAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException cancelled || cancelled.CancellationToken != cancellationToken)
            {
                _failure = ExceptionDispatchInfo.Capture(error);
                break;
            }
            foreach (var update in updates)
            {
                foreach (var content in update.Contents)
                {
                    switch (content)
                    {
                        case UsageContent { RawRepresentation: SessionStepEnded ended }:
                            tags.Cost(ended.Data.Cost);
                            break;
                        case UsageContent { RawRepresentation: SessionMessageAssistant { Cost: { } cost } }:
                            tags.Cost(cost);
                            break;
                    }
                }
                yield return update;
            }
        }
        foreach (var closingResult in mapper.CloseOpenCalls()) { yield return closingResult; }
        _failure?.Throw();
    }

    private async ValueTask<IReadOnlyList<AgentResponseUpdate>> ReadEventAsync(IEvent current, CancellationToken cancellationToken)
    {
        if (current is PermissionAsked asked)
        {
            await permissions.RespondAsync(asked, cancellationToken).ConfigureAwait(false);
        }

        if (current.Type == "server.connected")
        {
            return await RecoverAsync(current, cancellationToken).ConfigureAwait(false);
        }

        var eventSessionId = GetEventSessionId(current);
        var terminal = eventSessionId is not null && TurnOutcome.EndsTurn(current);
        // While the root turn is open, its own end starts the check, so another session's end needs no lookup.
        if (terminal && _delivered && (!_open || eventSessionId == sessionId))
        {
            await jobs.ObserveEndAsync(eventSessionId!).ConfigureAwait(false); // A terminal has a session id.
        }

        if (eventSessionId is not null && eventSessionId != sessionId) { return []; }
        ObserveInbox(current);
        if (!_open) { return []; }
        if (current is SessionStepStarted stepStarted) { tags.Step(stepStarted.Data.Model); }
        if (terminal) { EndTurn(current); }
        return mapper.MapUpdates(current);
    }

    private void ObserveInbox(IEvent current)
    {
        if (current is SessionInboxEnqueued enqueued && BackgroundNotice.Is(enqueued))
        {
            _notices.Add(enqueued.Data.InboxId);
        }
        else if (current is SessionInboxDelivered delivery)
        {
            if (delivery.Data.InboxId == promptId)
            {
                _delivered = true;
                cancellation.MarkDelivered();
            }
            _open |= delivery.Data.InboxId == promptId || (_delivered && _notices.Contains(delivery.Data.InboxId));
        }
    }

    private void EndTurn(IEvent terminal)
    {
        var shutdown = terminal.Type == "session.execution.interrupted";
        if (TurnOutcome.Failure(terminal) is { } failure && (shutdown || !_originalEnded))
        {
            _failure = ExceptionDispatchInfo.Capture(failure);
            _ended = true;
        }
        _open = false;
        _originalEnded = true;
    }

    private async ValueTask<IReadOnlyList<AgentResponseUpdate>> RecoverAsync(IEvent connected, CancellationToken cancellationToken)
    {
        var recovered = await refresh.RefreshAsync(_delivered, cancellationToken).ConfigureAwait(false);
        ObserveDelivery(recovered);
        if (!_delivered) { return []; }
        _open = recovered.Open;
        _originalEnded |= recovered.OriginalEnded;
        // An open turn still runs or waits for a restarted server to resume it, so its own end starts the check.
        if (!_open) { jobs.RequestCheck(); }
        return [.. mapper.MapUpdates(connected), .. recovered.Updates];
    }

    private async ValueTask<IReadOnlyList<AgentResponseUpdate>> ReadStoredRestAsync(CancellationToken cancellationToken)
    {
        var stored = await refresh.ReadAsync(cancellationToken).ConfigureAwait(false);
        ObserveDelivery(stored);
        if (stored.Failure is { } failure) { _failure = ExceptionDispatchInfo.Capture(failure); }
        _ended = true;
        return stored.Updates;
    }

    private void ObserveDelivery(TurnRefreshResult recovered)
    {
        if (_delivered && !recovered.Delivered)
        {
            throw new InvalidOperationException("Session error: the admitted prompt is missing from stored messages.");
        }
        _delivered |= recovered.Delivered;
        if (_delivered) { cancellation.MarkDelivered(); }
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
