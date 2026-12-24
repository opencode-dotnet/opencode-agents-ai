using System.Text.Json;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>The MCP servers of one session, and what other people in the same directory notice of them.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class McpServerTests(OpenCodeFixture fixture)
{
    private const string Theirs = """{"policies":[{"action":"mcp.use","resource":"forbidden","effect":"deny"}],"mcp":{"servers":{"@name":@server}}}""";
    private const string Code = "const seen = []; for (const call of [() => tools.shop.ping({}), () => tools.opencode.list_mcp_resources({}), () => tools.opencode.read_mcp_resource({ server: 'shop', uri: 'doc://one' })]) { try { seen.push(await call()) } catch (error) { seen.push(error.message) } } return seen";

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Server_Should_Be_There_For_The_Run_And_Its_Subagents_And_For_Nobody_Else(bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        var directory = await PrepareAsync("theirs");
        var steps = codeMode ? [Script.Code(Code)] : McpProgram.Everything;
        var other = "";
        var (pongs, asked) = (0, 0);
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null, codeMode);
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) => other += call.Tool == "write" ? OpenCodeFixture.Results(await person.RunAsync("by a person " + Script.Of(steps), cancellationToken: token)) : "",
            OnToolExecuteAfter = (call, _) => new(call is { Tool: "shop_ping", Error: null } ? Task.FromResult(Interlocked.Increment(ref pongs)) : Task.CompletedTask),
        }, codeMode, options =>
        {
            // The rule that allows a server in the run's session comes before the application's own.
            options.Permissions = [.. options.Permissions!, new PermissionRule { Action = "shop_*", Resource = "*", Effect = PermissionEffect.Ask }];
            options.OnPermissionRequest = (_, _) =>
            {
                Interlocked.Increment(ref asked);
                return new(new SessionPermissionReplyRequest { Decision = PermissionReply.Once });
            };
        });

        var run = agent.RunAsync(Script.Of([Script.Write("file.txt"), .. steps, Script.Subagent(steps)]));
        // Also while the server starts and ends.
        do { await person.RunAsync("by a person " + Script.Of(steps)); } while (!run.IsCompleted);

        await Assert.That(OpenCodeFixture.Results(await run)).Contains("RESOURCE-OF-shop").And.Contains("RESOURCE-OF-theirs").And.Contains("SECRET-OF-shop").And.Contains(codeMode ? "PONG-OF-shop" : "GUIDE-OF-shop");
        await Assert.That((pongs, asked)).IsEqualTo((2, 2));
        await Assert.That(other).Contains("RESOURCE-OF-theirs").And.Contains("TEMPLATE-OF-theirs");
        await AssertUnseenAsync(directory);
        await Assert.That((await fixture.ShowAsync(directory, "mcp")).Single()).Contains("theirs").And.DoesNotContain("shop"); // The run has ended.
    }

    [Test]
    public async Task Nobody_Else_Should_See_A_Server_While_The_Bridge_Waits_For_A_Lost_Application()
    {
        var directory = await PrepareAsync("theirs");
        using var healthy = fixture.Server.CreateClient();
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 } };
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        var shown = "";
        await using var person = OpenCodeFixture.Agent(healthy, directory, hooks: null);
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, _) =>
            {
                await connection.LeaveAsync();
                await person.RunAsync("by a person " + Script.Of(McpProgram.Everything), cancellationToken: CancellationToken.None);
                shown = (await fixture.ShowAsync(directory, "mcp")).Single();
            },
        });

        await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")])));
        await fixture.WaitUntilGoneAsync(directory, "mcp", "shop");

        await Assert.That(shown).Contains("shop"); // The other session has asked before the bridge took the server away.
        await AssertUnseenAsync(directory);
    }

    /// <summary>OpenCode switches a plugin off that gives it a wrong value, and with it everything that the bridge does for others.</summary>
    [Test]
    public async Task A_Wrong_Value_Should_Fail_Only_Its_Own_Run()
    {
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        var directory = await PrepareAsync("theirs");
        await using var agent = await AgentAsync(client, directory, "shop", more: options => options.McpServers = new Dictionary<string, IMcpServerConfig>(options.McpServers!.ToDictionary(StringComparer.Ordinal), StringComparer.Ordinal) { ["dead"] = new McpRemoteConfig { Url = "http://127.0.0.1:9/" } }, logger: logger);
        await using var wrong = await AgentAsync(client, directory, "wrong", more: options => options.McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["wrong"] = new McpRemoteConfig { Url = "http://127.0.0.1:9/", Timeout = new McpRemoteConfigTimeout { Startup = -5 } } });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.RunAsync("Hello"));

        await Assert.That(failure?.Message).IsEqualTo("OpenCode cannot use the MCP server 'wrong': its configuration is not valid.");
        await Assert.That(OpenCodeFixture.Results(await agent.RunAsync(Script.Of(McpProgram.Everything)))).Contains("PONG-OF-shop");
        await Assert.That(logger.Entries.Single().Message).Contains("'dead' could not start");
    }

    [Test]
    [Arguments("shop", "shop", "ping", "The OpenCode server has an MCP server with the ID 'shop' in this directory already")]
    [Arguments("shop", "shop_eu", "ping", "the rules for its tools would also hold for 'shop_eu'. Give your server another name.")]
    [Arguments("shop_eu", "shop", "eu_pay", "the rules for its tools would also hold for 'shop_eu_pay'. Give your server another name.")]
    [Arguments("shop_eu", "shop", "ping", null)]
    [Arguments("opencode", "shop", "ping", "the rules for its tools would also hold for 'opencode_")]
    [Arguments("forbidden", "shop", "ping", "The policy of the OpenCode server does not allow the MCP server 'forbidden'.")]
    public async Task A_Run_Should_Fail_Only_When_Its_Server_Would_Take_Something_From_Others(string own, string theirs, string tool, string? expected)
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = await AgentAsync(client, await PrepareAsync(theirs, tool), own);
        var run = () => agent.RunAsync(Script.Of([new Step(own + "_ping", new { })]));

        // Twice, because the server's tools of the first run must not count as those of somebody else.
        for (var i = 0; i < 2; i++)
        {
            if (expected is null) { await Assert.That(OpenCodeFixture.Results(await run())).Contains("PONG-OF-" + own); }
            else { await Assert.That((await Assert.ThrowsAsync<InvalidOperationException>(run))?.Message).Contains(expected); }
        }
    }

    [Test]
    [Arguments("shop", "because somebody added one with the same ID.")]
    [Arguments("shop_eu", "because the rules for its tools would also hold for 'shop_eu'.")]
    public async Task A_Run_Should_End_When_Another_Client_Adds_A_Server_With_Such_A_Name(string name, string reason)
    {
        using var client = fixture.Server.CreateClient();
        var directory = await PrepareAsync("other");
        await using var person = await AgentAsync(client, directory, name, more: options => options.McpServersPerSession = false);
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks { OnToolExecuteBefore = async (_, token) => await person.RunAsync("Hello", cancellationToken: token) }, more: options => options.McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["shop"] = new McpLocalConfig { Command = ["none"] } });

        await Assert.That((await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")]))))?.Message).Contains("The application's MCP server 'shop' cannot be used in this directory any more, " + reason);
        await Assert.That(OpenCodeFixture.Results(await person.RunAsync(Script.Of([new Step(name + "_ping", new { })])))).Contains("PONG-OF-" + name);
    }

    /// <summary>All that a session gets is in its next request to the model.</summary>
    private async Task AssertUnseenAsync(string directory)
    {
        var requests = fixture.ModelRequests.Where(request => request.Contains("by a person", StringComparison.Ordinal) && request.Contains(OpenCodeFixture.FileSystem.Path.GetFileName(directory), StringComparison.Ordinal)).ToList();
        await Assert.That(requests.Count).IsGreaterThan(1);
        await Assert.That(requests.Any(request => request.Contains("-OF-shop", StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>A directory whose configuration has a server of the user.</summary>
    private async Task<string> PrepareAsync(string name, string tool = "ping")
    {
        var directory = fixture.NewDirectory();
        var server = await McpProgram.WriteAsync(fixture, directory, name, tool);
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", OpenCodeFixture.Replace(OpenCodeFixture.Replace(Theirs, "@name", name), "@server", JsonSerializer.Serialize(new { type = "local", command = server.Command, environment = server.Environment })));
        return directory;
    }

    private async Task<OpenCodeAgent> AgentAsync(OpenCodeClient client, string directory, string server, OpenCodeHooks? hooks = null, bool codeMode = false, Action<OpenCodeAgentOptions>? more = null, RecordingLogger? logger = null)
    {
        var servers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { [server] = await McpProgram.WriteAsync(fixture, directory, server) };
        return OpenCodeFixture.Agent(client, directory, hooks, codeMode, options =>
        {
            (options.McpServersPerSession, options.McpServers) = (true, servers);
            more?.Invoke(options);
        }, logger);
    }
}
