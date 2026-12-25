using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>What the application adds to OpenCode for its session, as the bridge may know it: each by its ID.</summary>
internal sealed record BridgeAdditions(IReadOnlyDictionary<string, BridgeProvider> Providers, IReadOnlyDictionary<string, JsonObject> Agents, IReadOnlyDictionary<string, BridgeSkill> Skills, IReadOnlyDictionary<string, BridgeMcpServer> McpServers)
{
    /// <summary>
    /// The bridge denies the application's skills, subagents and MCP servers to every agent of the directory, so that other sessions do not use them. With
    /// these rules the run's session can, and its subagents have them too.
    /// </summary>
    public IEnumerable<PermissionRule> AllowForSession() => Allow("skill", Skills.Keys).Concat(Allow("subagent", Agents.Keys))
        .Concat(McpServers.Values.SelectMany(server => server.Rules).SelectMany(rule => Allow(rule.Key, [rule.Value])));

    [JsonIgnore]
    public bool IsEmpty => Providers.Count == 0 && Agents.Count == 0 && Skills.Count == 0 && McpServers.Count == 0;

    /// <exception cref="InvalidOperationException">Something of it cannot be used.</exception>
    public static async Task<BridgeAdditions> FromAsync(OpenCodeAgentOptions options, CancellationToken cancellationToken)
    {
        var skills = await BridgeSkill.ReadAllAsync(options.Skills ?? [], cancellationToken).ConfigureAwait(false);
        var agents = options.Agents ?? new Dictionary<string, ConfigAgent>(StringComparer.Ordinal);
        var servers = options is { McpServersPerSession: true, McpServers: { } own } ? own : new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal);
        CheckIds("MCP server", servers.Keys);
        CheckIds("skill", skills.Keys);
        CheckIds("agent", agents.Keys);
        return new(
            (options.Providers ?? new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal)).ToDictionary(provider => provider.Key, provider => BridgeProvider.From(provider.Key, provider.Value), StringComparer.Ordinal),
            agents.ToDictionary(agent => agent.Key, agent => BridgeAgent.ToJson(agent.Key, agent.Value), StringComparer.Ordinal),
            skills,
            servers.ToDictionary(server => server.Key, server => BridgeMcpServer.From(server.Key, server.Value), StringComparer.Ordinal));
    }

    /// <summary>An ID is a pattern in OpenCode's rules, and on Windows a pattern ignores upper and lower case. A rule for it must not hold for anything else.</summary>
    private static void CheckIds(string kind, IEnumerable<string> ids)
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (id.IndexOfAny(['*', '?']) >= 0) { throw new InvalidOperationException($"The {kind} '{id}' cannot be used: OpenCode takes '*' and '?' in an ID for a pattern, so its rules would hold for others too. Give it another ID."); }
            if (!known.Add(id)) { throw new InvalidOperationException($"The {kind} '{id}' cannot be used: the ID of another one differs only in upper and lower case. Give it another ID."); }
        }
    }

    private static IEnumerable<PermissionRule> Allow(string action, IEnumerable<string> ids) => ids.Select(id => new PermissionRule { Action = action, Resource = id, Effect = PermissionEffect.Allow });
}
