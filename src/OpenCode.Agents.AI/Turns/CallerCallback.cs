using Microsoft.Extensions.Logging;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Asks the application for an answer that OpenCode waits for.</summary>
internal sealed class CallerCallback(TimeSpan stopLimit, ILogger logger)
{
    /// <summary>Returns the callback's answer. When it gives none, declines the request on the server and throws the reason.</summary>
    /// <param name="callback">The application's callback.</param>
    /// <param name="request">What OpenCode asks.</param>
    /// <param name="sessionId">The session that asks, for the log.</param>
    /// <param name="decline">Declines the request on the server.</param>
    /// <param name="cancellationToken">The run's token.</param>
    public async ValueTask<TReply> AskAsync<TRequest, TReply>(Func<TRequest, CancellationToken, ValueTask<TReply>> callback, TRequest request, string sessionId,
        Func<CancellationToken, ValueTask> decline, CancellationToken cancellationToken)
    {
        try
        {
            // A callback that waits for a person, even one that blocks its thread, need not notice that the run was cancelled. Its late answer counts no more.
            return await Task.Run(async () => await callback(request, cancellationToken).ConfigureAwait(false), cancellationToken)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await DeclineAsync(sessionId, decline).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Declines a request whose run is about to fail. The caller gets that failure, so another one here is only logged.</summary>
    public async ValueTask DeclineAsync(string sessionId, Func<CancellationToken, ValueTask> decline)
    {
        try
        {
            // It must still be attempted after the caller has cancelled the run.
            using var limit = new CancellationTokenSource(stopLimit);
            await decline(limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
        {
            // The run stops its work on the server next.
            logger.StopFailed(error, sessionId);
        }
    }
}
