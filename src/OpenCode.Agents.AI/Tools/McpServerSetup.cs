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
        // The lambda is async so that a name which the SDK refuses at once does not leave the other requests behind unobserved.
        await Task.WhenAll(servers.Select(async server => await client.Experimental.AddMcpServerAsync(server.Key,
            new ExperimentalMcpAddRequest { Config = server.Value, Location = location }, cancellationToken: cancellationToken).ConfigureAwait(false))).ConfigureAwait(false);
#pragma warning restore OPENCODE001
        await CheckAsync(client, sessionId, servers.Keys, logger, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Logs which servers could not start. OpenCode adds such a server without an error.</summary>
    public static async Task CheckAsync(OpenCodeClient client, string sessionId, IEnumerable<string> servers, ILogger logger, CancellationToken cancellationToken)
    {
        if (!servers.Any()) { return; }
        var info = await client.Sessions.GetSessionClient(sessionId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        var location = new LocationSelector { Directory = info.Session.Location.Directory };
        var listed = await client.McpServers.ListMcpServersAsync(new McpListRequest { Location = location }, cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach (var server in listed.McpServers.Where(server => servers.Contains(server.Name, StringComparer.Ordinal)))
        {
            // Not OpenCode's own text: it can repeat the configured URL or the server's output, and with them a key.
            var problem = server.Status switch
            {
                McpStatusFailed => "could not start",
                McpStatusNeedsAuth when server.IntegrationId is null => "refuses the requests without a valid token in its Headers",
                McpStatusNeedsAuth => "needs a sign-in",
                _ => null,
            };
            if (problem is not null) { logger.McpServerNotUsable(server.Name, problem); }
        }
    }
}
