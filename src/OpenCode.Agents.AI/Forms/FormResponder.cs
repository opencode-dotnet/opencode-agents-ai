using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Forms;

/// <summary>Answers the forms of a run through the application's callback, and cancels them when there is none.</summary>
internal sealed class FormResponder(OpenCodeClient client, string sessionId, SessionOwnership ownership, FormOrigin origin,
    Func<FormInfo, CancellationToken, ValueTask<SessionFormReplyRequest?>>? onFormRequest, CallerCallback callback, ILogger logger)
{
    public const string QuestionCancelledMessage =
        "No handler is configured for questions, so the question was cancelled. Continue without an answer; make reasonable assumptions and state them.";

    public const string QuestionUnansweredMessage =
        "Nobody answered the question. Continue without an answer; make reasonable assumptions and state them.";

    /// <summary>The owner of a form that belongs to no session: an MCP server asks, and OpenCode does not say during which call.</summary>
    private const string NoSession = "global";

    private readonly HashSet<string> _answered = [with(StringComparer.Ordinal)];

    public async ValueTask ReconcileAsync(CancellationToken cancellationToken)
    {
        var response = await client.Sessions.GetSessionClient(sessionId).ListFormsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var form in response.Forms) { await RespondAsync(form, directory: null, cancellationToken).ConfigureAwait(false); }
    }

    public async ValueTask ReconcileLocationAsync(LocationSelector location, CancellationToken cancellationToken)
    {
        var response = await client.Forms.ListFormsAsync(new FormListRequest { Location = location }, cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var form in response.Forms) { await RespondAsync(form, location.Directory, cancellationToken).ConfigureAwait(false); }
    }

    /// <param name="form">The form that somebody has to answer.</param>
    /// <param name="directory">
    /// The directory that the form came from, or null when it is not known or in an OpenCode workspace. OpenCode finds a form without a
    /// session only through it, and its API takes no workspace there.
    /// </param>
    /// <param name="cancellationToken">The run's token.</param>
    public async ValueTask RespondAsync(FormInfo form, string? directory, CancellationToken cancellationToken)
    {
        var options = OpenCodeRequestOptions.NoThrow;
        if (form.SessionId == NoSession)
        {
            if (onFormRequest is null || directory is null || !await origin.IsRunAsync(form, directory, cancellationToken).ConfigureAwait(false)) { return; }
            options = new OpenCodeRequestOptions { ErrorBehavior = ErrorBehavior.NoThrow, Location = new LocationSelector { Directory = directory } };
        }
        else if (!await ownership.OwnsAsync(form.SessionId, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        if (!_answered.Add(form.Id)) { return; }
        var kind = form.Metadata is { } metadata && metadata.TryGetValue("kind", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
        var question = kind == "question";
        if (onFormRequest is null)
        {
            await CancelAsync(form, question ? QuestionCancelledMessage : null, options, cancellationToken).ConfigureAwait(false);
            // Before its first search a server asks whether it may search the web. Without an answer only that search fails, and the model goes on.
            if (kind == "websearch.provider") { logger.WebSearchNotAllowed(form.SessionId); }
            else if (!question) { throw new InvalidOperationException($"Session error: cancelled a request for input that this run cannot answer: {form.Title}"); }
            return;
        }

        if (!await IsPendingAsync(form, options, cancellationToken).ConfigureAwait(false)) { return; }
        var reply = await callback.AskAsync(onFormRequest, form, form.SessionId, token => CancelAsync(form, message: null, options, token), cancellationToken).ConfigureAwait(false);
        if (reply is null) { await CancelAsync(form, question ? QuestionUnansweredMessage : null, options, cancellationToken).ConfigureAwait(false); }
        else { await ReplyAsync(form, reply, options, cancellationToken).ConfigureAwait(false); }
    }

    private async ValueTask ReplyAsync(FormInfo form, SessionFormReplyRequest reply, OpenCodeRequestOptions options, CancellationToken cancellationToken)
    {
        var response = await client.Sessions.GetSessionClient(form.SessionId).ReplyToFormAsync(form.Id, reply, options, cancellationToken).ConfigureAwait(false);
        if (response.Error is FormInvalidAnswerError refused)
        {
            await callback.DeclineAsync(form.SessionId, token => CancelAsync(form, message: null, options, token)).ConfigureAwait(false);
            throw new InvalidOperationException($"OpenCode refused the answer to the form '{form.Title}': {refused.Message}");
        }

        response.EnsureSettled($"reply to form '{form.Id}'");
    }

    /// <summary>A question that is cancelled with a message lets the model go on; without one the model's step ends.</summary>
    private async ValueTask CancelAsync(FormInfo form, string? message, OpenCodeRequestOptions options, CancellationToken cancellationToken)
    {
        var response = await client.Sessions.GetSessionClient(form.SessionId).CancelFormAsync(form.Id,
            message is null ? null : new SessionFormCancelRequest { Message = message }, options, cancellationToken).ConfigureAwait(false);
        response.EnsureSettled($"cancellation of form '{form.Id}'");
    }

    /// <summary>Another client can answer first, and nobody should be asked for nothing.</summary>
    private async ValueTask<bool> IsPendingAsync(FormInfo form, OpenCodeRequestOptions options, CancellationToken cancellationToken)
    {
        var response = await client.Sessions.GetSessionClient(form.SessionId).GetFormAsync(form.Id, options, cancellationToken).ConfigureAwait(false);
        response.EnsureSettled($"lookup of form '{form.Id}'");
        return !response.IsError && response.Form.State is FormStatePending;
    }
}
