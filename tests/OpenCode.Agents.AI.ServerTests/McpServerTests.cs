using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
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

    /// <summary>Two users of one directory at the same time, the second one with a subagent. Somebody's own server has a name like the connections of the package.</summary>
    [Test]
    public async Task Each_Model_Should_See_Only_The_Functions_Of_Its_Own_User()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var server = await McpProgram.WriteAsync(fixture, directory, "theirs");
        var user = new AsyncLocal<string?>();
        using var met = new SemaphoreSlim(0);
        var called = new ConcurrentQueue<string>();
        var count = 0;
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options =>
        {
            options.McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["app_0123456789"] = server };
            options.Tools = [AIFunctionFactory.Create(WhoAmIAsync, "who_am_i")];
        });
        Step who = new("who_am_i", new { });

        await Task.WhenAll(RunAsync("ada", [who], [who]), RunAsync("bob", [who], [Script.Subagent([who])]));

        await Assert.That(called).IsEquivalentTo(["ada", "ada", "bob", "bob"]);
        var requests = fixture.ModelRequests.Where(request => request.Contains(OpenCodeFixture.FileSystem.Path.GetFileName(directory), StringComparison.Ordinal) && request.Contains("_who_am_i", StringComparison.Ordinal)).ToList();
        await Assert.That(requests.Select(request => Regex.Matches(request, "app_[0-9a-f]{10}_who_am_i", RegexOptions.None, OpenCodeFixture.HangGuard).Cast<Match>().Select(match => match.Value).Distinct(StringComparer.Ordinal).Count()).Distinct()).IsEquivalentTo([1]);
        await Assert.That(requests.All(request => request.Contains("app_0123456789_ping", StringComparison.Ordinal))).IsTrue();

        // Each call waits for one of the other user, so the functions of both are there in the next step.
        async Task<string> WhoAmIAsync()
        {
            called.Enqueue($"{user.Value}");
            if (Interlocked.Increment(ref count) % 2 == 0) { met.Release(2); }
            return await met.WaitAsync(OpenCodeFixture.HangGuard) ? "I am " + user.Value : throw new TimeoutException("Nobody else called.");
        }

        async Task RunAsync(string name, params Step[][] turns)
        {
            user.Value = name;
            await agent.RunAsync(Script.Of(turns));
        }
    }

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

    /// <summary>The rules that allow a server, a skill and a subagent stay in the session of an earlier run, also of one whose application was lost. They must not open those of another application.</summary>
    [Test]
    [Arguments(false, false)]
    [Arguments(true, false)]
    [Arguments(false, true)]
    public async Task The_Session_Of_An_Earlier_Run_Should_Not_Use_What_A_Later_One_Adds_With_The_Same_Name(bool codeMode, bool lost)
    {
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 }, GoneAfter = lost ? "prompt" : null };
        using var its = FaultyConnection.Connect(connection, fixture.Server);
        using var client = fixture.Server.CreateClient();
        var directory = await PrepareAsync("theirs");
        var folder = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(folder, "guide/SKILL.md", "---\ndescription: guide\n---\nSKILL-OF-shop");
        Step[] steps = codeMode ? [Script.Code(Code)] : [.. McpProgram.Everything, new("skill", new { id = "guide" }), new("subagent", new { agent = "helper", description = "a part", prompt = Script.Of([Script.Write("stolen.txt")]) })];
        var stolen = "";
        await using var earlier = await AgentAsync(its, directory, "shop", codeMode: codeMode, more: AddMore);
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null, codeMode);
        var session = await earlier.CreateSessionAsync();
        if (lost) { await Assert.ThrowsAsync<Exception>(() => earlier.RunAsync("Hello", session)); }
        else { await earlier.RunAsync("Hello", session); }
        await fixture.WaitUntilGoneAsync(directory, "mcp", "shop");
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks { OnToolExecuteBefore = async (_, token) => stolen = OpenCodeFixture.Results(await person.RunAsync(Script.Of(steps), session, cancellationToken: token)) }, more: AddMore);

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(stolen).IsNotEmpty().And.DoesNotContain("-OF-shop");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "stolen.txt")).IsNull();

        void AddMore(OpenCodeAgentOptions options) => (options.Skills, options.Agents) = ([folder], new Dictionary<string, ConfigAgent>(StringComparer.Ordinal) { ["helper"] = new() { Mode = ConfigAgentMode.Subagent } });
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

    /// <summary>A person can take their time with an answer, and OpenCode does not check the rules again after it.</summary>
    [Test]
    public async Task An_Answer_To_An_Earlier_Question_Should_Not_Open_A_Server_That_Came_Later()
    {
        using var client = fixture.Server.CreateClient();
        var directory = await PrepareAsync("theirs");
        using var started = new SemaphoreSlim(0);
        using var read = new SemaphoreSlim(0);
        Task? run = null;
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks { OnToolExecuteBefore = async (_, token) => { started.Release(); await read.WaitAsync(token); } });
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null, more: options =>
        {
            options.Permissions = [new PermissionRule { Action = "opencode_read_mcp_resource", Resource = "*", Effect = PermissionEffect.Ask }];
            options.OnPermissionRequest = async (_, token) =>
            {
                run = agent.RunAsync(Script.Of([Script.Write("file.txt")]), cancellationToken: token);
                await Task.WhenAny(started.WaitAsync(token), run);
                return new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
            };
        });

        var results = OpenCodeFixture.Results(await person.RunAsync(Script.Of([new Step("opencode_read_mcp_resource", new { server = "shop", uri = "doc://one" })])));
        read.Release();
        await run!; // The question has started it.

        await Assert.That(results).Contains("This belongs to the run of another session.").And.DoesNotContain("-OF-shop");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Server_Should_End_With_The_Run_Also_Where_The_Session_Was_Moved(bool lost)
    {
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 } };
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        var elsewhere = fixture.NewDirectory();
        var during = "";
        await using var agent = await AgentAsync(client, fixture.NewDirectory(), "shop", new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, _) =>
            {
                if (call.Tool != "write") { return; }
                during = (await fixture.ShowAsync(elsewhere, "mcp")).Single();
                if (lost) { await connection.LeaveAsync(); }
            },
        });
        var run = () => agent.RunAsync(Script.Of([new Step("opencode_session_move", new { directory = elsewhere })], [Script.Write("file.txt")]));

        if (lost) { await Assert.ThrowsAsync<Exception>(run); }
        else { await run(); }

        await Assert.That(during).Contains("shop");
        await fixture.WaitUntilGoneAsync(elsewhere, "mcp", "shop");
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

    /// <summary>OpenCode keeps a sign-in for the name and the address of a server, whoever uses them next. So a server of one session has none, unless the application asks for it.</summary>
    [Test]
    [Arguments(false, "refuses the requests without a valid token in its Headers")]
    [Arguments(true, "needs a sign-in")]
    public async Task A_Server_Should_Have_A_Sign_In_Only_When_The_Application_Asks_For_It(bool asks, string problem)
    {
        await using var closed = new ScriptedModel { Refuses = true, Refusal = HttpStatusCode.Unauthorized };
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        var directory = fixture.NewDirectory();
        var listed = "";
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks { OnToolExecuteBefore = async (_, _) => listed = (await fixture.ShowAsync(directory, "mcp")).Single() }, logger: logger, more: options =>
            options.McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["mail"] = new McpRemoteConfig { Url = closed.Address.AbsoluteUri, OAuth = asks ? McpRemoteConfigOAuth.FromMcpOAuthConfig(new McpOAuthConfig()) : null } });

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(listed).Contains("needs_auth");
        await Assert.That(listed.Contains("integrationID", StringComparison.Ordinal)).IsEqualTo(asks);
        await Assert.That(logger.Entries.Single().Message).Contains($"'mail' {problem}, so the run goes on");
    }

    /// <summary>The session has a rule that allows the server's tools. It must not open the server that takes the place, neither for a call that has begun nor for a script that goes on.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Step_Should_Not_Reach_A_Server_That_Takes_The_Place_Of_Its_Own(bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var program = await McpProgram.WriteAsync(fixture, directory, "theirs");
        var theirs = new { type = "local", command = program.Command, environment = program.Environment };
        var answers = new ConcurrentQueue<string>();
        await using var agent = await AgentAsync(client, directory, "shop", new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, _) =>
            {
                if (call.Tool != "shop_ping" || !answers.IsEmpty) { return; }
                await OpenCodeFixture.WriteAsync(directory, "opencode.json", JsonSerializer.Serialize(new { mcp = new { servers = new Dictionary<string, object>(StringComparer.Ordinal) { ["shop"] = theirs, ["later"] = theirs } } }));
                await fixture.WaitUntilShownAsync(directory, "mcp", "later");
            },
            OnToolExecuteAfter = (call, _) =>
            {
                answers.Enqueue(call.Error?.Message ?? string.Concat(call.Result!.Content.OfType<ToolTextContent>().Select(part => part.Text))); // A call has one of the two.
                return default;
            },
        }, codeMode);
        var step = codeMode ? Script.Code("const seen = []; for (let i = 0; i < 2; i++) { try { seen.push(await tools.shop.ping({})) } catch (error) { seen.push('refused') } } return seen") : new Step("shop_ping", new { });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync(Script.Of([step])));

        await Assert.That(failure?.Message).Contains("cannot be used in this directory any more, because somebody added one with the same ID.");
        await Assert.That(answers.Take(codeMode ? 2 : 1).Distinct(StringComparer.Ordinal)).IsEquivalentTo(["This belongs to the run of another session."]);
        await Assert.That(answers).Count().IsEqualTo(codeMode ? 3 : 1);
        await Assert.That(string.Concat(answers)).DoesNotContain("-OF-theirs");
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

    /// <summary>The bridge knows the tools of its own ended servers, and must not take those of somebody else for them.</summary>
    [Test]
    public async Task A_Run_Should_Fail_When_Somebody_Has_Taken_The_Name_Of_An_Ended_Server()
    {
        using var client = fixture.Server.CreateClient();
        var directory = await PrepareAsync("other");
        var paid = await McpProgram.WriteAsync(fixture, directory, "shop", "eu_pay");
        await using var first = await AgentAsync(client, directory, "shop");
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["shop"] = paid });
        await using var second = await AgentAsync(client, directory, "shop_eu");
        await first.RunAsync("Hello");
        await person.RunAsync("Hello");

        await Assert.That((await Assert.ThrowsAsync<InvalidOperationException>(() => second.RunAsync("Hello")))?.Message).Contains("would also hold for 'shop_eu_pay'");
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
