using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Permissions;

internal sealed class PermissionResponder(SessionsClient sessions, string sessionId, SessionOwnership ownership,
    Func<PermissionRequest, CancellationToken, ValueTask<SessionPermissionReplyRequest>>? onPermissionRequest,
    CallerCallback callback, Func<string, bool>? isAnswer = null, Func<string, string>? nameToDecideBy = null)
{
    public const string NoHandlerMessage = "No permission handler is configured, so the request was rejected. Continue without this action.";

    private readonly HashSet<string> _answered = [with(StringComparer.Ordinal)];

    public async ValueTask ReconcileAsync(CancellationToken cancellationToken)
    {
        var response = await sessions.GetSessionClient(sessionId).ListRequestsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var request in response.Requests)
        {
            await RespondAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    public async ValueTask ReconcileLocationAsync(PermissionsClient pending, LocationSelector location, CancellationToken cancellationToken)
    {
        var response = await pending.ListRequestsAsync(new PermissionRequestListRequest { Location = location },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var request in response.Requests)
        {
            await RespondAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }

    public ValueTask RespondAsync(PermissionAsked asked, CancellationToken cancellationToken) => RespondAsync(new PermissionRequest
    {
        Id = asked.Data.Id,
        SessionId = asked.Data.SessionId,
        Action = asked.Data.Action,
        Resources = asked.Data.Resources,
        Save = asked.Data.Save,
        Metadata = asked.Data.Metadata,
        Source = asked.Data.Source,
        Message = asked.Data.Message,
    }, cancellationToken);

    public async ValueTask RespondAsync(PermissionRequest request, CancellationToken cancellationToken)
    {
        if (!await ownership.OwnsAsync(request.SessionId, cancellationToken).ConfigureAwait(false) || !_answered.Add(request.Id))
        {
            return;
        }

        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Reject, Message = NoHandlerMessage };
        if (isAnswer?.Invoke(request.Action) is true) { reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once }; }
        else if (onPermissionRequest is not null)
        {
            if (!await IsPendingAsync(request, cancellationToken).ConfigureAwait(false)) { return; }
            PermissionRequest asked;
            try
            {
                var name = nameToDecideBy?.Invoke(request.Action) ?? request.Action;
                asked = name == request.Action ? request : request with { Action = name };
            }
            catch (OpenCodeToolException refusal)
            {
                await ReplyAsync(request, new SessionPermissionReplyRequest { Decision = PermissionReply.Reject, Message = refusal.Message }, cancellationToken).ConfigureAwait(false);
                return;
            }

            reply = await callback.AskAsync(async (shown, token) => await onPermissionRequest(shown, token).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The permission callback returned no reply."),
                asked, request.SessionId, token => ReplyAsync(request, new SessionPermissionReplyRequest { Decision = PermissionReply.Reject }, token), cancellationToken).ConfigureAwait(false);
        }

        await ReplyAsync(request, reply, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A rejection also settles the other requests of its step, and nobody should be asked about those again.</summary>
    private async ValueTask<bool> IsPendingAsync(PermissionRequest request, CancellationToken cancellationToken)
    {
        var response = await sessions.GetSessionClient(request.SessionId)
            .GetPermissionAsync(request.Id, OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        response.EnsureSettled($"lookup of permission request '{request.Id}'");
        return !response.IsError;
    }

    private async ValueTask ReplyAsync(PermissionRequest request, SessionPermissionReplyRequest reply, CancellationToken cancellationToken)
    {
        var response = await sessions.GetSessionClient(request.SessionId)
            .ReplyToPermissionAsync(request.Id, reply, OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        response.EnsureSettled($"permission reply for request '{request.Id}'");
    }
}
