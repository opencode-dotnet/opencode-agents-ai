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
        // An item moves from the inbox to the stored messages, so reading in this order cannot miss it.
        var inbox = (await client.Sessions.GetSessionClient(prompt.SessionId).ListInboxAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Inbox;
        var stored = await ReadAsync(cancellationToken).ConfigureAwait(false);
        stored = stored with
        {
            Directory = root.Session.Location.Directory,
            Queued = [.. inbox.OfType<SessionInboxSynthetic>().Where(BackgroundNotice.Is).Select(notice => notice.Id)],
        };
        // Neither queued nor delivered: another client cancelled it.
        return stored.Delivered || inbox.Any(item => item.Id == prompt.Id) ? stored : stored with { Failure = stored.Failure ?? TurnOutcome.PromptCancelled() };
    }

    /// <summary>Where a subagent works, or null when its session was deleted.</summary>
    public async ValueTask<string?> FindDirectoryAsync(string subagentId, CancellationToken cancellationToken)
    {
        try
        {
            var found = await client.Sessions.GetSessionClient(subagentId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            return found.Session.Location.Directory;
        }
        catch (OpenCodeApiException error) when (error.Status == 404)
        {
            return null;
        }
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
        return new(false, false, 0, 0, [], false, [], end is null ? null : TurnOutcome.FailureBeforeDelivery(end));
    }

    private TurnRefreshResult Reconcile(List<ISessionMessageInfo> messages)
    {
        // Live events for the same content can still arrive.
        mapper.BeginRecovery();
        var open = false;
        var openedAt = 0d;
        var ended = 0;
        var taken = new List<string>();
        var originalFailed = false;
        Exception? failure = null;
        var selected = new List<ISessionMessageInfo>();
        foreach (var message in messages)
        {
            if (Opener(message) is { } opener)
            {
                taken.Add(opener.Id);
                if (!open) { (open, openedAt) = (true, opener.Created); }
            }
            if (!open) { continue; }
            selected.Add(message);
            if (message.Type != "idle") { continue; }
            open = false;
            failure ??= TurnOutcome.Failure(message);
            originalFailed = ended++ == 0 && failure is not null;
            // The run ends there, so the answer to a later notice does not belong to it.
            if (originalFailed) { break; }
        }
        return new(true, open, openedAt, ended, taken, originalFailed, mapper.Reconcile(selected), failure);
    }

    private (string Id, double Created)? Opener(ISessionMessageInfo message) => message switch
    {
        SessionMessageUser user when user.Id == prompt.Id => (user.Id, user.Time.Created),
        SessionMessageSynthetic notice when BackgroundNotice.Is(notice) => (notice.Id, notice.Time.Created),
        _ => null,
    };
}
