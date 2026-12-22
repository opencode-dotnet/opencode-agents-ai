using System.Text.Json;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Forms;

/// <summary>Cancels the forms of a run, because nobody is there to fill them in.</summary>
internal sealed class FormResponder(OpenCodeClient client, string sessionId, SessionOwnership ownership)
{
    public const string QuestionCancelledMessage =
        "No handler is configured for questions, so the question was cancelled. Continue without an answer; make reasonable assumptions and state them.";

    public async ValueTask ReconcileAsync(CancellationToken cancellationToken)
    {
        var response = await client.Sessions.GetSessionClient(sessionId).ListFormsAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await CancelAsync(response.Forms, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask ReconcileLocationAsync(LocationSelector location, CancellationToken cancellationToken)
    {
        var response = await client.Forms.ListFormsAsync(new FormListRequest { Location = location }, cancellationToken: cancellationToken).ConfigureAwait(false);
        await CancelAsync(response.Forms, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Cancels a question with feedback, so the model goes on; any other form fails the run.</summary>
    public async ValueTask CancelAsync(FormInfo form, CancellationToken cancellationToken)
    {
        if (!await ownership.OwnsAsync(form.SessionId, cancellationToken).ConfigureAwait(false)) { return; }

        var question = form.Metadata is { } metadata && metadata.TryGetValue("kind", out var kind)
            && kind.ValueKind == JsonValueKind.String && kind.GetString() == "question";
        var response = await client.Sessions.GetSessionClient(form.SessionId).CancelFormAsync(form.Id,
            question ? new SessionFormCancelRequest { Message = QuestionCancelledMessage } : null,
            OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        response.EnsureSettled($"cancellation of form '{form.Id}'");
        // Another client can have answered it in the meantime.
        if (!question && !response.IsError) { throw new InvalidOperationException($"Session error: cancelled a request for input that this run cannot answer: {form.Title}"); }
    }

    private async ValueTask CancelAsync(IReadOnlyList<FormInfo> forms, CancellationToken cancellationToken)
    {
        foreach (var form in forms) { await CancelAsync(form, cancellationToken).ConfigureAwait(false); }
    }
}
