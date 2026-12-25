using System.Text.Json.Nodes;
using OpenCode.Agents.AI.Tools;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>An MCP server of the application that only its session can use. OpenCode's API shows the name and the state, not the configuration.</summary>
/// <param name="Config">The server with the names of OpenCode's configuration. The SDK does not offer its own way to write one.</param>
/// <param name="Rules">What a session needs for it, as action and resource. The bridge denies exactly this to everybody else.</param>
internal sealed record BridgeMcpServer(JsonObject Config, IReadOnlyDictionary<string, string> Rules)
{
    /// <exception cref="InvalidOperationException">The SDK does not know the kind of server.</exception>
    public static BridgeMcpServer From(string name, IMcpServerConfig server) => new(Convert(name, server), new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AgentTools.Normalize(name) + "_*"] = "*",
        ["opencode_read_mcp_resource"] = name + ":*",
        ["opencode_list_mcp_events"] = name,
        ["opencode_watch_mcp_event"] = name,
        ["skill"] = string.Join("%5C", string.Join("%2F", name.Split('/')).Split('\\')) + ":*",
    });

    private static JsonObject Convert(string name, IMcpServerConfig server) => BridgeModel.Object(
    [
        .. (IEnumerable<(string, JsonNode?)>)(server switch
        {
            McpLocalConfig local => [("command", BridgeModel.Strings(local.Command)), ("cwd", local.Cwd), ("environment", Texts(local.Environment))],
            McpRemoteConfig remote => [("url", remote.Url), ("headers", Texts(remote.Headers)), ("oauth", OAuth(remote)), ("identity", remote.Identity)],
            _ => throw new InvalidOperationException($"The MCP server '{name}' cannot be used: its type '{server.Type}' is neither 'local' nor 'remote'."),
        }),
        ("type", server.Type),
        ("disabled", server.Disabled),
        ("codemode", server.Codemode),
        ("timeout", server.Timeout is { } timeout ? BridgeModel.Object(("startup", timeout.Startup), ("catalog", timeout.Catalog), ("execution", timeout.Execution)) : null),
        ("protocol", server.Protocol?.Value),
        ("pool", server.Pool),
    ]);

    private static JsonObject? Texts(IReadOnlyDictionary<string, string>? values) => values is null ? null : new(values.Select(value => KeyValuePair.Create(value.Key, (JsonNode?)value.Value)));

    /// <summary>OpenCode keeps a sign-in under the name and the address of a server, and the next server with both would use it, also for another user. With <c>false</c> it keeps and uses none.</summary>
    private static JsonNode? OAuth(McpRemoteConfig remote) => remote.OAuth switch
    {
        null when remote.Identity is null => false,
        null => null,
        { Kind: McpRemoteConfigOAuthKind.Boolean } oauth => oauth.Boolean,
        { Kind: McpRemoteConfigOAuthKind.McpOAuthConfig, McpOAuthConfig: var own } => BridgeModel.Object(("client_id", own.ClientId), ("client_secret", own.ClientSecret), ("scope", own.Scope),
            ("callback_port", own.CallbackPort), ("redirect_uri", own.RedirectUri), ("auth_server_metadata_url", own.AuthServerMetadataUrl)),
        { } oauth => JsonNode.Parse(oauth.Unknown.GetRawText()),
    };
}
