using System.Text.Json;
using OpenCode.Agents.AI.Tools;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Forms;

/// <summary>
/// Decides whether an MCP server's form can come from this run. OpenCode names the server and the directory, but not the call, so
/// the run must be calling a tool of that server at this moment. A script in the background does not tell what it calls, so it counts for every server.
/// </summary>
internal sealed class FormOrigin(OpenCodeClient client, string sessionId, SessionOwnership ownership)
{
    /// <summary>The running call is in the newest answer; only a few messages can follow it.</summary>
    private const int NewestMessages = 10;

    /// <summary>Also adds the run's scripts that work at this moment to <paramref name="working"/>. What they call can come to light later.</summary>
    public async ValueTask<bool> IsRunAsync(FormInfo form, string directory, ISet<string> working, CancellationToken cancellationToken)
    {
        if (form.Metadata is not { } metadata || !metadata.TryGetValue("server", out var server) || server.ValueKind != JsonValueKind.String) { return false; }
        var name = AgentTools.Normalize(server.GetString()!); // The kind was checked above.
        var active = (await client.Sessions.GetActiveAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Active;
        foreach (var id in active.Keys)
        {
            if (await ownership.OwnsAsync(id, cancellationToken).ConfigureAwait(false)
                && await IsCallingAsync(client.Sessions.GetSessionClient(id), name, directory, working, cancellationToken).ConfigureAwait(false)) { return true; }
        }

#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        var scripts = await client.Experimental.ListJobsAsync(
            new ExperimentalJobListRequest { SessionId = sessionId, Descendants = true, Kind = JobKind.Codemode, Status = JobStatus.Running },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var sessions = scripts.Jobs.OfType<JobCodeMode>().Select(job => job.SessionId).Distinct(StringComparer.Ordinal).ToArray();
#pragma warning restore OPENCODE001
        foreach (var id in sessions)
        {
            if (await IsInAsync(client.Sessions.GetSessionClient(id), directory, cancellationToken).ConfigureAwait(false)) { return true; }
        }

        return false;
    }

    private async ValueTask<bool> IsCallingAsync(SessionClient session, string server, string directory, ISet<string> working, CancellationToken cancellationToken)
    {
        if (!await IsInAsync(session, directory, cancellationToken).ConfigureAwait(false)) { return false; }
        var newest = await session.ListMessagesAsync(new SessionMessageListRequest { Limit = NewestMessages, Order = ListOrder.Descending },
            OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        if (!Exists(newest)) { return false; }
        var running = newest.Messages.OfType<SessionMessageAssistant>().SelectMany(message => message.Content).OfType<SessionMessageAssistantTool>()
            .Where(tool => tool.State is SessionMessageToolStateRunning).ToArray();
        working.UnionWith(running.Where(tool => tool.Name == AgentTools.CodeModeAction).Select(tool => tool.Id));
        return running.Any(tool => tool.Name == AgentTools.CodeModeAction && IsScriptCalling(server, ((SessionMessageToolStateRunning)tool.State).Metadata))
            || (running.Any(tool => tool.Name.StartsWith(server + "_", StringComparison.Ordinal)) && await HasToolOfAsync(server, running, directory, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Whether a script has a call of the server open, for example <c>shop.order</c>.</summary>
    private static bool IsScriptCalling(string server, IReadOnlyDictionary<string, JsonElement> metadata) =>
        metadata.TryGetValue("toolCalls", out var calls) && calls.ValueKind == JsonValueKind.Array
        && calls.EnumerateArray().Any(call => call.GetProperty("status").ValueEquals("running") && call.GetProperty("tool").ToString().StartsWith(server + ".", StringComparison.Ordinal));

    /// <summary>The tool <c>shop_eu_order</c> begins like one of the server <c>shop</c>, too. It belongs to the server with the longest name.</summary>
    private async ValueTask<bool> HasToolOfAsync(string server, IReadOnlyCollection<SessionMessageAssistantTool> running, string directory, CancellationToken cancellationToken)
    {
        var listed = await client.McpServers.ListMcpServersAsync(new McpListRequest { Location = new LocationSelector { Directory = directory } }, cancellationToken: cancellationToken).ConfigureAwait(false);
        var longer = listed.McpServers.Select(other => AgentTools.Normalize(other.Name) + "_").Where(other => other.Length > server.Length + 1).ToArray();
        return running.Any(tool => tool.Name.StartsWith(server + "_", StringComparison.Ordinal) && !longer.Any(other => tool.Name.StartsWith(other, StringComparison.Ordinal)));
    }

    private static async ValueTask<bool> IsInAsync(SessionClient session, string directory, CancellationToken cancellationToken)
    {
        var info = await session.GetAsync(OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        return Exists(info) && info.Session.Location.Directory == directory;
    }

    /// <summary>A subagent's session can be deleted while the form of another run is looked at. Any other error ends the run.</summary>
    private static bool Exists(OpenCodeResponse response)
    {
        if (response.Error is SessionNotFoundError) { return false; }
        response.EnsureSettled("lookup of a session");
        return true;
    }
}
