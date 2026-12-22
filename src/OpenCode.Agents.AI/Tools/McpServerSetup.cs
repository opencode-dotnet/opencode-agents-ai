using Microsoft.Extensions.Logging;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tools;

/// <summary>Makes the application's MCP servers available in a session's directory.</summary>
internal static class McpServerSetup
{
    /// <summary>
    /// Adds them in every run, because OpenCode forgets them when it restarts; it ignores one that it already has. It never removes
    /// one, because another session in the directory can be using it.
    /// </summary>
    public static async Task AddAsync(OpenCodeClient client, string sessionId, IReadOnlyDictionary<string, IMcpServerConfig>? servers,
        ILogger logger, CancellationToken cancellationToken)
    {
        if (servers is not { Count: > 0 }) { return; }
        var info = await client.Sessions.GetSessionClient(sessionId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var location = new LocationSelector { Directory = info.Session.Location.Directory };
#pragma warning disable OPENCODE001 // The SDK marks the call that adds an MCP server as experimental.
        await Task.WhenAll(servers.Select(server => client.Experimental.AddMcpServerAsync(server.Key,
            new ExperimentalMcpAddRequest { Config = server.Value, Location = location }, cancellationToken: cancellationToken))).ConfigureAwait(false);
#pragma warning restore OPENCODE001

        // The answer to the call above is a success even when the server could not start.
        var listed = await client.McpServers.ListMcpServersAsync(new McpListRequest { Location = location }, cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var server in listed.McpServers.Where(server => servers.ContainsKey(server.Name)))
        {
            var error = server.Status switch
            {
                McpStatusFailed failed => failed.Error,
                McpStatusNeedsAuth needsAuth => needsAuth.Error,
                _ => null,
            };
            if (error is not null) { logger.McpServerNotUsable(server.Name, error); }
        }
    }
}
