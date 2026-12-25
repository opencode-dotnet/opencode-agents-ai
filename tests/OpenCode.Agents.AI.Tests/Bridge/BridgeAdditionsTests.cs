using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class BridgeAdditionsTests
{
    internal static readonly BridgeAdditions None = new(new Dictionary<string, BridgeProvider>(StringComparer.Ordinal), new Dictionary<string, JsonObject>(StringComparer.Ordinal), new Dictionary<string, BridgeSkill>(StringComparer.Ordinal), new Dictionary<string, BridgeMcpServer>(StringComparer.Ordinal));

    [Test]
    public async Task AllowForSession_Should_Allow_Exactly_The_Applications_Own()
    {
        var additions = None with
        {
            Agents = new Dictionary<string, JsonObject>(StringComparer.Ordinal) { ["helper"] = [] },
            Skills = new Dictionary<string, BridgeSkill>(StringComparer.Ordinal) { ["guide"] = new("path", "text") },
            McpServers = new Dictionary<string, BridgeMcpServer>(StringComparer.Ordinal) { ["shop"] = new([], new Dictionary<string, string>(StringComparer.Ordinal) { ["shop_*"] = "*" }) },
        };

        await Assert.That(additions.AllowForSession()).IsEquivalentTo([Allow("skill", "guide"), Allow("subagent", "helper"), Allow("shop_*", "*")]);
        await Assert.That(None.AllowForSession()).IsEmpty();
        await Assert.That((additions.IsEmpty, None.IsEmpty)).IsEqualTo((false, true));
    }

    [Test]
    public async Task An_Mcp_Server_Should_Keep_Every_Field_And_Name_Its_Rules()
    {
        var oauth = new McpOAuthConfig { ClientId = "a", ClientSecret = "b", Scope = "c", CallbackPort = 1, RedirectUri = "d", AuthServerMetadataUrl = "e" };
        var texts = new Dictionary<string, string>(StringComparer.Ordinal) { ["f"] = "g" };
        IMcpServerConfig[] servers =
        [
            new McpLocalConfig { Command = ["h", "i"], Cwd = "j", Environment = texts, Disabled = false, Codemode = true, Timeout = new() { Startup = 2, Catalog = 3, Execution = 4 }, Protocol = McpProtocol.Legacy, Pool = true },
            new McpRemoteConfig { Url = "k", Headers = texts, OAuth = McpRemoteConfigOAuth.FromMcpOAuthConfig(oauth), Identity = "l", Disabled = false, Codemode = true, Timeout = new() { Startup = 2, Catalog = 3, Execution = 4 }, Protocol = McpProtocol.Auto, Pool = true },
            new McpRemoteConfig { Url = "k", OAuth = McpRemoteConfigOAuth.FromBoolean(value: false) },
        ];

        foreach (var server in servers) { await Assert.That(JsonNode.DeepEquals(BridgeMcpServer.From("x", server).Config, JsonSerializer.SerializeToNode(server))).IsTrue(); }
        await Assert.That(BridgeMcpServer.From("x", new McpRemoteConfig { Url = "k", Identity = "l" }).Config.ContainsKey("oauth")).IsFalse(); // The identity is the sign-in.
        // A field that a later SDK adds has no value here, and then this fails.
        await Assert.That(servers.Take(2).Append<object>(oauth).SelectMany(server => server.GetType().GetProperties().Where(property => property.GetValue(server) is null))).IsEmpty();
        await Assert.That(BridgeMcpServer.From("my.shop/eu", servers[0]).Rules.Select(rule => rule.Key + " " + rule.Value))
            .IsEquivalentTo(["my_shop_eu_* *", "opencode_read_mcp_resource my.shop/eu:*", "opencode_list_mcp_events my.shop/eu", "opencode_watch_mcp_event my.shop/eu", "skill my.shop%2Feu:*"]);
    }

    [Test]
    [Arguments("agent", "taken", "The OpenCode server has an agent with the ID 'x' in this directory already, or with one that differs only in upper and lower case, so the application's own one cannot be used there. Nothing was sent. Give it another ID.")]
    [Arguments("skill", "taken", "The OpenCode server has a skill with the ID 'x' in this directory already, or with one that differs only in upper and lower case, so the application's own one cannot be used there. Nothing was sent. Give it another ID.")]
    [Arguments("provider", "forbidden", "The policy of the OpenCode server does not allow the provider 'x'. Nothing was sent.")]
    [Arguments("agent", "different", "Another run uses the agent 'x' with another content in this directory. Give one of them another ID.")]
    [Arguments("mcp", "forbidden", "The policy of the OpenCode server does not allow the MCP server 'x'. Nothing was sent.")]
    [Arguments("skill", "bad front matter", "OpenCode cannot use the skill 'x': bad front matter")]
    public async Task A_Problem_Should_Say_What_To_Do(string kind, string reason, string expected) =>
        await Assert.That(new BridgeProblem(kind, "x", reason).Describe()).IsEqualTo(expected);

    [Test]
    [Arguments("*", "x", "The agent '*' cannot be used: OpenCode takes '*' and '?' in an ID for a pattern, so its rules would hold for others too. Give it another ID.")]
    [Arguments("revie?", "x", "The agent 'revie?' cannot be used: OpenCode takes '*' and '?' in an ID for a pattern, so its rules would hold for others too. Give it another ID.")]
    [Arguments("review", "Review", "The agent 'Review' cannot be used: the ID of another one differs only in upper and lower case. Give it another ID.")]
    public async Task FromAsync_Should_Refuse_An_Id_Whose_Rules_Would_Hold_For_Others(string first, string second, string expected)
    {
        ArgumentNullException.ThrowIfNull(first);
        ArgumentNullException.ThrowIfNull(second);
        var options = new OpenCodeAgentOptions { Agents = new Dictionary<string, ConfigAgent>(StringComparer.Ordinal) { [first] = new(), [second] = new() } };

        await Assert.That(async () => await BridgeAdditions.FromAsync(options, CancellationToken.None)).Throws<InvalidOperationException>().WithMessage(expected, StringComparison.Ordinal);
    }

    private static PermissionRule Allow(string action, string resource) => new() { Action = action, Resource = resource, Effect = PermissionEffect.Allow };
}
