using OpenCode.Agents.AI.Permissions;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal sealed class TurnRefresh(OpenCodeClient client, string sessionId, string promptId,
    PermissionResponder permissions, TurnEventMapper mapper)
{
    public async ValueTask<TurnRefreshResult> RefreshAsync(bool delivered, CancellationToken cancellationToken)
    {
        await permissions.ReconcileLocationAsync(client.Permissions, cancellationToken).ConfigureAwait(false);
        var messages = await ReadMessagesAsync(cancellationToken).ConfigureAwait(false);
        if (delivered || messages is not null) { mapper.BeginRecovery(); }
        return Reconcile(messages);
    }

    public async ValueTask<TurnRefreshResult> ReadAsync(CancellationToken cancellationToken) =>
        Reconcile(await ReadMessagesAsync(cancellationToken).ConfigureAwait(false));

    private async ValueTask<List<ISessionMessageInfo>?> ReadMessagesAsync(CancellationToken cancellationToken)
    {
        var session = client.Sessions.GetSessionClient(sessionId);
        var messages = new List<ISessionMessageInfo>();
        string? cursor = null;
        do
        {
            var response = await session.ListMessagesAsync(new SessionMessageListRequest
            {
                Limit = 200,
                Order = cursor is null ? ListOrder.Descending : null,
                Cursor = cursor,
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
            foreach (var message in response.Messages)
            {
                if (message is SessionMessageUser user && user.Id == promptId)
                {
                    messages.Reverse();
                    return messages;
                }
                messages.Add(message);
            }
            cursor = response.Cursor.Next;
        } while (cursor is not null);
        return null;
    }

    private TurnRefreshResult Reconcile(List<ISessionMessageInfo>? messages)
    {
        if (messages is null) { return new(false, false, false, [], null); }
        var open = true;
        var originalEnded = false;
        Exception? failure = null;
        var selected = new List<ISessionMessageInfo>();
        foreach (var message in messages)
        {
            open |= BackgroundNotice.Is(message);
            if (!open) { continue; }
            selected.Add(message);
            if (message.Type != "idle") { continue; }
            open = false;
            originalEnded = true;
            failure ??= TurnOutcome.Failure(message);
        }
        return new(true, open, originalEnded, mapper.Reconcile(selected), failure);
    }
}
