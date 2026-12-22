using System.Text.Json;
using OpenCode.Agents.AI.Tools;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Forms;

/// <summary>
/// Decides whether an MCP server's form can come from this run. OpenCode names the server and the directory, but not the call, so
/// the run must be calling a tool of that server at this moment, or run a script, which can call every server.
/// </summary>
internal sealed class FormOrigin(OpenCodeClient client, string sessionId, SessionOwnership ownership)
{
    /// <summary>The running call is in the newest answer; only a few messages can follow it.</summary>
    private const int NewestMessages = 10;

    public async ValueTask<bool> IsRunAsync(FormInfo form, string directory, CancellationToken cancellationToken)
    {
        if (form.Metadata is not { } metadata || !metadata.TryGetValue("server", out var server) || server.ValueKind != JsonValueKind.String) { return false; }
        var prefix = AgentTools.Normalize(server.GetString()!) + "_"; // The kind was checked above.
        var active = (await client.Sessions.GetActiveAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Active;
        foreach (var id in active.Keys)
        {
            if (await ownership.OwnsAsync(id, cancellationToken).ConfigureAwait(false)
                && await IsCallingAsync(client.Sessions.GetSessionClient(id), prefix, directory, cancellationToken).ConfigureAwait(false)) { return true; }
        }

#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        var scripts = await client.Experimental.ListJobsAsync(
            new ExperimentalJobListRequest { SessionId = sessionId, Descendants = true, Kind = JobKind.Codemode, Status = JobStatus.Running },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return scripts.Jobs.OfType<JobCodeMode>().Any();
#pragma warning restore OPENCODE001
    }

    private static async ValueTask<bool> IsCallingAsync(SessionClient session, string prefix, string directory, CancellationToken cancellationToken)
    {
        var info = await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        if (info.Session.Location.Directory != directory) { return false; }
        var newest = await session.ListMessagesAsync(new SessionMessageListRequest { Limit = NewestMessages, Order = ListOrder.Descending },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return newest.Messages.OfType<SessionMessageAssistant>().SelectMany(message => message.Content).OfType<SessionMessageAssistantTool>()
            .Any(tool => tool.State is SessionMessageToolStateRunning && (tool.Name == AgentTools.CodeModeAction || tool.Name.StartsWith(prefix, StringComparison.Ordinal)));
    }
}
