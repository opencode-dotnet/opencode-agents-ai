using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Decides whether a session belongs to a run: it is the run's session, or its parents lead to it.</summary>
internal sealed class SessionOwnership(SessionsClient sessions, string sessionId)
{
    private readonly Dictionary<string, bool> _owned = new(StringComparer.Ordinal) { [sessionId] = true };

    public async ValueTask<bool> OwnsAsync(string candidateId, CancellationToken cancellationToken)
    {
        try
        {
            return await LookUpAsync(candidateId, cancellationToken).ConfigureAwait(false);
        }
        catch (OpenCodeException)
        {
            // Not remembered, so the session's next request asks the server again.
            return false;
        }
    }

    /// <summary>Like <see cref="OwnsAsync"/> for a question that is asked only once: a failed request is an error. A deleted session does no work.</summary>
    public async ValueTask<bool> OwnsOrFailsAsync(string candidateId, CancellationToken cancellationToken)
    {
        try
        {
            return await LookUpAsync(candidateId, cancellationToken).ConfigureAwait(false);
        }
        catch (OpenCodeApiException error) when (error.Status == 404)
        {
            return false;
        }
    }

    private async ValueTask<bool> LookUpAsync(string candidateId, CancellationToken cancellationToken)
    {
        if (!_owned.TryGetValue(candidateId, out var owned))
        {
            var response = await sessions.GetSessionClient(candidateId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            owned = response.Session.ParentId is { } parentId && await LookUpAsync(parentId, cancellationToken).ConfigureAwait(false);
            _owned[candidateId] = owned;
        }

        return owned;
    }
}
