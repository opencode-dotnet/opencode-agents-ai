using Microsoft.Extensions.Logging;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Asks the application for an answer that OpenCode waits for.</summary>
internal sealed class CallerCallback(string sessionId, TimeSpan stopLimit, ILogger logger)
{
    /// <summary>Returns the callback's answer. When it gives none, declines the request on the server and throws the reason.</summary>
    public async ValueTask<TReply> AskAsync<TRequest, TReply>(Func<TRequest, CancellationToken, ValueTask<TReply>> callback, TRequest request,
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
            try
            {
                // Settlement must still be attempted after the caller cancels the callback.
                using var limit = new CancellationTokenSource(stopLimit);
                await decline(limit.Token).ConfigureAwait(false);
            }
            catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
            {
                // The caller gets the reason why the callback gave no answer, and the run stops its work on the server.
                logger.StopFailed(error, sessionId);
            }

            throw;
        }
    }
}
