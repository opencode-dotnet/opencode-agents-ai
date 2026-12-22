using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Stops on the server what a run that does not finish leaves behind.</summary>
internal sealed class RunCancellation(OpenCodeClient client, RunPrompt prompt)
{
    /// <summary>All steps together: a server that is gone or stuck must not hold the caller.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    public async Task CancelAsync(bool delivered)
    {
        // Not the caller's token, which is usually cancelled already.
        using var limit = new CancellationTokenSource(Limit);
        var token = limit.Token;
        var session = client.Sessions.GetSessionClient(prompt.SessionId);
        await AttemptAsync(() => session.CancelInboxAsync(prompt.Id, cancellationToken: token)).ConfigureAwait(false);
        var since = prompt.AdmittedAt;
        if (!delivered)
        {
            // The server answers the same for a delivered prompt, and its message exists only then.
            var stored = await AttemptAsync(() => session.GetMessageAsync(prompt.Id, cancellationToken: token)).ConfigureAwait(false);
            if (stored is null) { return; }
            // The admission time is not known when the answer to the prompt request was lost.
            if (stored.Message is SessionMessageUser user) { since = Math.Min(since, user.Time.Created); }
        }

        // The turn first, so that it cannot start another job after the list was read.
        await AttemptAsync(() => session.InterruptAsync(cancellationToken: token)).ConfigureAwait(false);
#pragma warning disable OPENCODE001 // The SDK marks its job list and job cancellation as experimental.
        var listed = await AttemptAsync(() => client.Experimental.ListJobsAsync(
            new ExperimentalJobListRequest { SessionId = prompt.SessionId, Descendants = true }, cancellationToken: token)).ConfigureAwait(false);
        var started = listed?.Jobs.Where(job => job.Time?.Started >= since
            && job.Status == JobStatus.Running && job is JobSubagent or JobCodeMode or JobShell { Persistent: not true }) ?? [];
        // Quiet: a notice of the cancellation would start a new turn.
        await Task.WhenAll(started.Select(job => AttemptAsync(() => client.Experimental.CancelJobAsync(
            job.Id!, new ExperimentalJobCancelRequest { Quiet = true }, cancellationToken: token)))).ConfigureAwait(false); // These kinds always have an id.
#pragma warning restore OPENCODE001
    }

    private static async Task<T?> AttemptAsync<T>(Func<Task<T>> step) where T : class
    {
        T? response = null;
        try
        {
            response = await step().ConfigureAwait(false);
        }
        // slopwatch-ignore: SW003 Best-effort cleanup: the caller already gets the reason why the run stopped.
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
        {
            // The next steps still run.
        }
        return response;
    }
}
