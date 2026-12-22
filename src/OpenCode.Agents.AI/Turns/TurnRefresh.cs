using OpenCode.Agents.AI.Forms;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal sealed class TurnRefresh(OpenCodeClient client, RunPrompt prompt,
    PermissionResponder permissions, FormResponder forms, TurnEventMapper mapper)
{
    /// <summary>Answers what was asked while the stream was away, then reads the stored messages.</summary>
    public async ValueTask<TurnRefreshResult> RefreshAsync(CancellationToken cancellationToken)
    {
        var root = await client.Sessions.GetSessionClient(prompt.SessionId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var location = new LocationSelector { Directory = root.Session.Location.Directory };
        await permissions.ReconcileLocationAsync(client.Permissions, location, cancellationToken).ConfigureAwait(false);
        await forms.ReconcileLocationAsync(location, cancellationToken).ConfigureAwait(false);
        return await ReadAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the stored messages back to the run's prompt.</summary>
    public async ValueTask<TurnRefreshResult> ReadAsync(CancellationToken cancellationToken)
    {
        var messages = new List<ISessionMessageInfo>();
        var newestFirst = client.Sessions.GetSessionClient(prompt.SessionId).EnumerateMessagesAsync(
            new SessionMessageListRequest { Limit = 200, Order = ListOrder.Descending }, cancellationToken: cancellationToken);
        await foreach (var message in newestFirst.ConfigureAwait(false))
        {
            messages.Add(message);
            if (message is SessionMessageUser user && user.Id == prompt.Id)
            {
                messages.Reverse();
                return Reconcile(messages);
            }
        }
        // The prompt is still queued.
        var end = messages.OfType<SessionMessageIdle>().FirstOrDefault(idle => idle.Time.Created >= prompt.AdmittedAt);
        return new(false, false, 0, false, [], end is null ? null : TurnOutcome.FailureBeforeDelivery(end));
    }

    private TurnRefreshResult Reconcile(List<ISessionMessageInfo> messages)
    {
        // Live events for the same content can still arrive.
        mapper.BeginRecovery();
        var open = false;
        var openedAt = 0d;
        var originalEnded = false;
        Exception? failure = null;
        var selected = new List<ISessionMessageInfo>();
        foreach (var message in messages)
        {
            if (!open && OpenedAt(message) is { } created) { (open, openedAt) = (true, created); }
            if (!open) { continue; }
            selected.Add(message);
            if (message.Type != "idle") { continue; }
            open = false;
            originalEnded = true;
            failure ??= TurnOutcome.Failure(message);
        }
        return new(true, open, openedAt, originalEnded, mapper.Reconcile(selected), failure);
    }

    private double? OpenedAt(ISessionMessageInfo message) => message switch
    {
        SessionMessageUser user when user.Id == prompt.Id => user.Time.Created,
        SessionMessageSynthetic notice when BackgroundNotice.Is(notice) => notice.Time.Created,
        _ => null,
    };
}
