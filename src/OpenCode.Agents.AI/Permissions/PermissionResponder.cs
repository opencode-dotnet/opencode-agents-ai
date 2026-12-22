using System.Runtime.ExceptionServices;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Permissions;

internal sealed class PermissionResponder(SessionsClient sessions, string sessionId, SessionOwnership ownership,
    Func<PermissionRequest, CancellationToken, ValueTask<SessionPermissionReplyRequest>>? onPermissionRequest, TimeSpan stopLimit)
{
    public const string NoHandlerMessage = "No permission handler is configured, so the request was rejected. Continue without this action.";

    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);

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
        if (onPermissionRequest is not null)
        {
            try
            {
                reply = await onPermissionRequest(request, cancellationToken).ConfigureAwait(false)
                    ?? throw new InvalidOperationException("The permission callback returned no reply.");
            }
            catch (Exception error)
            {
                try
                {
                    // Settlement must still be attempted after the caller cancels the callback.
                    using var limit = new CancellationTokenSource(stopLimit);
                    await ReplyAsync(request, new SessionPermissionReplyRequest { Decision = PermissionReply.Reject }, limit.Token).ConfigureAwait(false);
                }
                catch (Exception rejectionError)
                {
                    throw new AggregateException(error, rejectionError);
                }

                ExceptionDispatchInfo.Capture(error).Throw();
                throw;
            }
        }

        await ReplyAsync(request, reply, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask ReplyAsync(PermissionRequest request, SessionPermissionReplyRequest reply, CancellationToken cancellationToken)
    {
        var response = await sessions.GetSessionClient(request.SessionId)
            .ReplyToPermissionAsync(request.Id, reply, OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        response.EnsureSettled($"permission reply for request '{request.Id}'");
    }
}
