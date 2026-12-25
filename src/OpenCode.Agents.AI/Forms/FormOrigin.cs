using System.Text.Json;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Tools;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Forms;

/// <summary>
/// Decides whether an MCP server's form can come from this run. OpenCode names the server and the directory, but not the call, so
/// the run must be calling a tool of that server at this moment. A script in the background does not tell what it calls, so it counts for every server.
/// </summary>
internal sealed class FormOrigin(OpenCodeClient client, string sessionId, SessionOwnership ownership, ILogger logger)
{
    /// <summary>The running call is in the newest answer; only a few messages can follow it.</summary>
    private const int NewestMessages = 10;

    private readonly HashSet<string> _told = [with(StringComparer.Ordinal)];

    /// <summary>Also adds the run's scripts that work at this moment to <paramref name="working"/>. What they call can come to light later.</summary>
    public async ValueTask<bool> IsRunAsync(FormInfo form, string directory, ISet<string> working, CancellationToken cancellationToken)
    {
        if (form.Metadata is not { } metadata || !metadata.TryGetValue("server", out var server) || server.ValueKind != JsonValueKind.String) { return false; }
        var name = AgentTools.Normalize(server.GetString()!); // The kind was checked above.
        var active = (await client.Sessions.GetActiveAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Active;
        var others = new List<string>();
        string? longer = null;
        foreach (var id in active.Keys)
        {
            if (!await ownership.OwnsAsync(id, cancellationToken).ConfigureAwait(false)) { others.Add(id); continue; }
            var running = await RunningAsync(client.Sessions.GetSessionClient(id), directory, cancellationToken).ConfigureAwait(false);
            working.UnionWith(running.Where(tool => tool.Name == AgentTools.CodeModeAction).Select(tool => tool.Id));
            if (!IsCalling(name, running)) { continue; }
            longer = await LongerNameAsync(name, running, directory, cancellationToken).ConfigureAwait(false);
            if (longer is null) { return true; }
        }

        if (longer is not null)
        {
            if (!await IsAnyCallingAsync(others, name, directory, cancellationToken).ConfigureAwait(false)) { return true; }
            if (_told.Add(name)) { logger.FormOriginUnclear(server.GetString()!, longer); } // As above.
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

    private async ValueTask<bool> IsAnyCallingAsync(IEnumerable<string> sessions, string server, string directory, CancellationToken cancellationToken)
    {
        foreach (var id in sessions)
        {
            var running = await RunningAsync(client.Sessions.GetSessionClient(id), directory, cancellationToken).ConfigureAwait(false);
            if (IsCalling(server, running)) { return true; }
        }

        return false;
    }

    /// <summary>The tools that a session in the directory runs at this moment.</summary>
    private static async ValueTask<SessionMessageAssistantTool[]> RunningAsync(SessionClient session, string directory, CancellationToken cancellationToken)
    {
        if (!await IsInAsync(session, directory, cancellationToken).ConfigureAwait(false)) { return []; }
        var newest = await session.ListMessagesAsync(new SessionMessageListRequest { Limit = NewestMessages, Order = ListOrder.Descending },
            OpenCodeRequestOptions.NoThrow, cancellationToken).ConfigureAwait(false);
        if (!Exists(newest)) { return []; }
        return [.. newest.Messages.OfType<SessionMessageAssistant>().SelectMany(message => message.Content).OfType<SessionMessageAssistantTool>().Where(tool => tool.State is SessionMessageToolStateRunning)];
    }

    private static bool IsCalling(string server, IEnumerable<SessionMessageAssistantTool> running) =>
        running.Any(tool => IsToolOf(server, tool) || IsScriptCalling(server, tool));

    private static bool IsToolOf(string server, SessionMessageAssistantTool tool) => tool.Name.StartsWith(server + "_", StringComparison.Ordinal);

    /// <summary>Whether a script has a call of the server open, for example <c>shop.order</c>.</summary>
    private static bool IsScriptCalling(string server, SessionMessageAssistantTool tool) =>
        tool is { Name: AgentTools.CodeModeAction, State: SessionMessageToolStateRunning { Metadata: var metadata } } && metadata.TryGetValue("toolCalls", out var calls) && calls.ValueKind == JsonValueKind.Array
        && calls.EnumerateArray().Any(call => call.GetProperty("status").ValueEquals("running") && call.GetProperty("tool").ToString().StartsWith(server + ".", StringComparison.Ordinal));

    /// <summary>
    /// The tool <c>shop_eu_order</c> can be <c>order</c> of the server <c>shop_eu</c> or <c>eu_order</c> of <c>shop</c>, and OpenCode does not say which. The
    /// longest name counts. This returns it when no running tool can belong to <paramref name="server"/> alone.
    /// </summary>
    private async ValueTask<string?> LongerNameAsync(string server, IReadOnlyCollection<SessionMessageAssistantTool> running, string directory, CancellationToken cancellationToken)
    {
        if (running.Any(tool => IsScriptCalling(server, tool))) { return null; }
        var listed = await client.McpServers.ListMcpServersAsync(new McpListRequest { Location = new LocationSelector { Directory = directory } }, cancellationToken: cancellationToken).ConfigureAwait(false);
        var longer = listed.McpServers.Select(other => other.Name).Where(other => AgentTools.Normalize(other).Length > server.Length).ToArray();
        var fitting = running.Where(tool => IsToolOf(server, tool)).Select(tool => Array.Find(longer, other => IsToolOf(AgentTools.Normalize(other), tool))).ToArray();
        return Array.Exists(fitting, other => other is null) ? null : fitting[0];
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
