using System.Collections.Concurrent;
using System.Text.Json;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>The skills and agents that an application adds, and what other people in the same directory notice of them.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class AdditionsServerTests(OpenCodeFixture fixture)
{
    private const string Lead = "own-lead";

    [Test]
    public async Task A_Skill_Should_Be_There_For_The_Run_And_Its_Subagents_And_For_Nobody_Else()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var folder = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        // A colon or a tag without quotes is no valid YAML, but other coding agents write it.
        await OpenCodeFixture.WriteAsync(folder, "deep/my-skill/SKILL.md", $"---\nname: [My] skill\ndescription: Use when: {mark}\n---\nBody {mark}\n");
        await OpenCodeFixture.WriteAsync(folder, "deep/my-skill/reference.md", "beside it");
        string? other = null;
        var readers = new ConcurrentQueue<string>();
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null);
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteAfter = (call, _) =>
            {
                if (call is { Tool: "skill", Error: null }) { readers.Enqueue(call.SessionId); }
                return default;
            },
            OnToolExecuteBefore = async (call, token) =>
            {
                if (call.Tool == "write") { other = OpenCodeFixture.Results(await person.RunAsync("by a person " + Script.Of([new Step("skill", new { id = "my-skill" })]), cancellationToken: token)); }
            },
        }, more: options => options.Skills = [folder]);

        var response = await agent.RunAsync("by the run " + Script.Of([new Step("skill", new { id = "my-skill" }), Script.Write("file.txt"), Script.Subagent([new Step("skill", new { id = "my-skill" })])]));

        await Assert.That(OpenCodeFixture.Results(response)).Contains("Body " + mark).And.Contains("reference.md");
        await Assert.That(readers.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(2);
        await Assert.That(other).DoesNotContain(mark);
        var requests = fixture.ModelRequests.Where(request => request.Contains(mark, StringComparison.Ordinal)).ToList();
        await Assert.That(requests.Any(request => request.Contains("by the run", StringComparison.Ordinal))).IsTrue();
        await Assert.That(requests.Any(request => request.Contains("by a person", StringComparison.Ordinal))).IsFalse();
        await Assert.That((await fixture.ShowAsync(directory, "skill")).Single()).DoesNotContain(mark); // The run has ended.
    }

    /// <summary>OpenCode writes the heading of the list only when it has a subagent itself.</summary>
    [Test]
    [Arguments("OpenCode's own subagents", """{}""")]
    [Arguments("no other subagent", """{"agents":{"general":{"disabled":true},"explore":{"disabled":true}}}""")]
    public async Task A_Subagent_Should_Be_There_For_The_Run_And_Its_Subagents_And_For_Nobody_Else(string beside, string configuration)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", configuration);
        var mark = Guid.NewGuid().ToString("N");
        string? other = null;
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null);
        await using var agent = With(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                if (call.Tool == "write") { other = OpenCodeFixture.Results(await person.RunAsync("by a person " + Script.Of([Start("own-first", Script.Write("person.txt"))]), cancellationToken: token)); }
            },
        }, ("own-first", new() { Description = "first " + mark, Mode = ConfigAgentMode.Subagent, System = "SYSTEM " + mark }),
            ("own-second", new() { Mode = ConfigAgentMode.All }),
            ("own-hidden", new() { Description = "hidden " + mark, Mode = ConfigAgentMode.Subagent, Hidden = true }),
            ("own-primary", new() { Description = "primary " + mark, Mode = ConfigAgentMode.Primary }));

        await agent.RunAsync("by the run " + Script.Of([Script.Write("file.txt"), Start("own-first", Start("own-second", Script.Write("deep.txt")))]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "deep.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "person.txt")).IsNull();
        var mine = fixture.ModelRequests.Where(request => request.Contains("by the run", StringComparison.Ordinal) && request.Contains(mark, StringComparison.Ordinal)).ToList();
        await Assert.That(mine).IsNotEmpty();
        await Assert.That(mine[0].Split(["Available subagents:"], StringSplitOptions.None).Length).IsEqualTo(2);
        await Assert.That(mine[0].Contains("- explore: ", StringComparison.Ordinal)).IsEqualTo(beside == "OpenCode's own subagents");
        await Assert.That(mine[0]).Contains("- own-first: first " + mark + "\\n- own-second: This subagent should only be called when explicitly requested.").And.DoesNotContain("hidden " + mark).And.DoesNotContain("primary " + mark);
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("SYSTEM " + mark, StringComparison.Ordinal))).IsTrue();
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("by a person", StringComparison.Ordinal) && request.Contains(mark, StringComparison.Ordinal))).IsFalse();
        await Assert.That((await fixture.ShowAsync(directory, "agent")).Single()).DoesNotContain(mark); // The run has ended.
    }

    /// <summary>The user allows to edit and forbids commands, for all agents. The application's agent forbids to edit, and sets all that it can.</summary>
    [Test]
    public async Task An_Agent_Should_Have_Its_Own_Rules_After_Those_Of_The_User()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", """{"permissions":[{"action":"edit","resource":"*","effect":"allow"},{"action":"shell","resource":"*","effect":"deny"}]}""");
        await using var agent = With(client, directory, hooks: null, (Lead, new()
        {
            System = "SYSTEM " + mark,
            Description = "The lead",
            Mode = ConfigAgentMode.All,
            Hidden = true,
            Color = "#ff8800",
            Steps = 5,
            Model = ConfigModelSelection.FromText("p/m"),
            Request = new ConfigAgentRequest { Body = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["seen"] = JsonSerializer.SerializeToElement(mark) } },
            Permissions = [new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Deny }],
        }));

        await agent.RunAsync(Script.Of([Script.Write("file.txt"), new Step("shell", new { command = "echo x > shell.txt" })]));

        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("SYSTEM " + mark, StringComparison.Ordinal))).IsTrue();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "shell.txt")).IsNull();
    }

    /// <summary>Without a default and without <c>build</c>, OpenCode starts a new session with the first agent of its list.</summary>
    [Test]
    [MatrixDataSource]
    public async Task A_New_Session_Of_Somebody_Else_Should_Start_As_Before([Matrix("primary", "all")] string mode, [Matrix("while the run lasts", "after a crash")] string when, [Matrix(true, false)] bool plan)
    {
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        using var healthy = fixture.Server.CreateClient();
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 } };
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        var configuration = OpenCodeFixture.Replace("""{"agents":{"build":{"disabled":true},@plan"mine":{"mode":"primary","system":"MINE @mark"}}}""", "@mark", mark);
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", OpenCodeFixture.Replace(configuration, "@plan", plan ? "" : "\"plan\":{\"disabled\":true},"));
        await using var person = OpenCodeFixture.Agent(healthy, directory, hooks: null);
        await fixture.WaitUntilShownAsync(directory, "agent", "MINE");
        var before = (await fixture.ShowAsync(directory, "agent")).Single();
        await using var agent = With(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, token) =>
            {
                if (when == "after a crash") { await connection.LeaveAsync(); }
                else { await person.RunAsync("by a person " + mark, cancellationToken: token); }
            },
        }, ("own-" + mode, new() { Mode = mode, System = "OWN " + mark }));

        if (when == "after a crash")
        {
            await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")])));
            await person.RunAsync("by a person " + mark);
            // The bridge waits ten seconds before the application counts as gone.
            await fixture.WaitUntilGoneAsync(directory, "agent", "OWN " + mark);
        }
        else { await agent.RunAsync(Script.Of([Script.Write("file.txt")])); }

        await Assert.That((await fixture.ShowAsync(directory, "agent")).Single()).IsEqualTo(before);
        var requests = fixture.ModelRequests.Where(request => request.Contains("by a person " + mark, StringComparison.Ordinal)).ToList();
        await Assert.That(requests).IsNotEmpty();
        await Assert.That(requests.Any(request => request.Contains("MINE " + mark, StringComparison.Ordinal))).IsEqualTo(!plan);
        await Assert.That(requests.Any(request => request.Contains("OWN " + mark, StringComparison.Ordinal))).IsFalse();
    }

    [Test]
    [Arguments("a built-in agent", "The OpenCode server has an agent with the ID 'build' in this directory already, or with one that differs only in upper and lower case, so the application's own one cannot be used there. Nothing was sent. Give it another ID.")]
    [Arguments("a built-in agent in another case", "The OpenCode server has an agent with the ID 'Build' in this directory already, ")]
    [Arguments("a skill of the project", "The OpenCode server has a skill with the ID 'there' in this directory already, or with one that differs only in upper and lower case, so the application's own one cannot be used there. Nothing was sent. Give it another ID.")]
    [Arguments("a forbidden skill", "The policy of the OpenCode server does not allow the skill 'forbidden'. Nothing was sent.")]
    [Arguments("a skill that nobody can read", "OpenCode cannot use the skill 'broken': ")]
    [Arguments("a skill with a list", "OpenCode cannot use the skill 'broken': its front matter has no fields")]
    [Arguments("a skill without a text", "OpenCode cannot use the skill 'broken': its 'description' is no text")]
    public async Task A_Run_Should_Say_What_Of_The_Application_Cannot_Be_Used(string what, string expected)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var folder = fixture.NewDirectory();
        var id = what switch { "a skill of the project" => "there", "a forbidden skill" => "forbidden", _ => "broken" };
        await OpenCodeFixture.WriteAsync(folder, id + "/SKILL.md", what switch { "a skill that nobody can read" => "---\nname: [\n---\nBody", "a skill with a list" => "---\n- one\n---\nBody", "a skill without a text" => "---\ndescription:\n---\nBody", _ => "Body" });
        await OpenCodeFixture.WriteAsync(directory, ".opencode/skills/there/SKILL.md", "---\ndescription: The project's own\n---\nBody");
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", """{"policies":[{"action":"skill.use","resource":"forbidden","effect":"deny"}]}""");
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options =>
        {
            if (what is "a built-in agent" or "a built-in agent in another case") { options.Agents = new Dictionary<string, ConfigAgent>(StringComparer.Ordinal) { [what == "a built-in agent" ? "build" : "Build"] = new() }; }
            else { options.Skills = [folder]; }
        });

        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("Hello", session));

        await Assert.That(failure?.Message).StartsWith(expected);
        // A rule that stays would open the project's own skill or agent, for example where the session's rules deny it.
        var rules = (await client.Sessions.GetSessionClient(session.SessionId!).GetAsync()).Session.Permissions; // The run has created it.
        await Assert.That(rules?.Select(rule => rule.Action)).IsEquivalentTo(["execute"]); // The session was created with this one.
    }

    /// <summary>A directory has one list, so two runs cannot give one name two meanings there.</summary>
    [Test]
    public async Task Two_Runs_Should_Share_A_Name_Only_With_The_Same_Content()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        var elsewhere = Named(client, fixture.NewDirectory(), "other " + mark);
        var different = Named(client, directory, "other " + mark);
        var same = Named(client, directory, "first " + mark);
        var refused = new ConcurrentQueue<string?>();
        var stillThere = false;
        await using var agent = Named(client, directory, "first " + mark, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                // The run's own subagent writes, too.
                if (call.Tool != "write" || !refused.IsEmpty) { return; }
                refused.Enqueue((await Assert.ThrowsAsync<InvalidOperationException>(() => different.RunAsync("Hello", cancellationToken: token)))?.Message);
                await same.RunAsync(Script.Of([Start("own-shared", Script.Write("same.txt"))]), cancellationToken: token);
                stillThere = (await fixture.ShowAsync(directory, "agent")).Single().Contains("SYSTEM first " + mark, StringComparison.Ordinal);
                await elsewhere.RunAsync("by another directory " + Script.Of([Start("own-shared")]), cancellationToken: token);
            },
        });

        await agent.RunAsync(Script.Of([Script.Write("file.txt")], [Start("own-shared", Script.Write("own.txt"))]));
        var session = await different.CreateSessionAsync();
        await different.RunAsync("later " + Script.Of([Start("own-shared", Script.Write("later.txt"))]), session);

        await Assert.That(refused.Single()).IsEqualTo("Another run uses the agent 'own-shared' with another content in this directory. Give one of them another ID.");
        await Assert.That(stillThere).IsTrue();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "same.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "own.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "later.txt")).IsEqualTo("written");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("SYSTEM other " + mark, StringComparison.Ordinal))).IsTrue();
        foreach (var other in new[] { elsewhere, different, same }) { await other.DisposeAsync(); }
    }

    [Test]
    [Arguments("agent", "own-late")]
    [Arguments("agent", "Own-Late")]
    [Arguments("skill", "own-late")]
    [Arguments("skill", "Own-Late")]
    public async Task A_Run_Should_Fail_When_Its_Id_Is_Taken_Later(string kind, string theirs)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var folder = fixture.NewDirectory();
        string? refusal = null;
        var use = kind == "agent" ? Start("own-late", Script.Write("file.txt")) : new Step("skill", new { id = "own-late" });
        await OpenCodeFixture.WriteAsync(folder, "own-late/SKILL.md", "---\ndescription: The application's\n---\nBody");
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, _) =>
            {
                await OpenCodeFixture.WriteAsync(directory, kind == "agent" ? $".opencode/agents/{theirs}.md" : $".opencode/skills/{theirs}/SKILL.md", "---\ndescription: LATER\nmode: subagent\n---\nTheirs");
                await fixture.WaitUntilShownAsync(directory, kind, "LATER");
            },
            OnToolExecuteAfter = (call, _) =>
            {
                refusal ??= call.Error?.Message ?? "It was used.";
                return default;
            },
        }, more: options =>
        {
            if (kind == "agent") { options.Agents = new Dictionary<string, ConfigAgent>(StringComparer.Ordinal) { ["own-late"] = new() { Description = "The application's", Mode = ConfigAgentMode.Subagent } }; }
            else { options.Skills = [folder]; }
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync(Script.Of([use])));

        await Assert.That(refusal).Contains("This belongs to the run of another session.");
        await Assert.That(failure?.Message).Contains($"The application's {kind} 'own-late' cannot be used in this directory any more, because somebody added one with the same ID.");
        await Assert.That((await fixture.ShowAsync(directory, kind)).Single()).Contains("LATER").And.DoesNotContain("The application's");
    }

    /// <summary>OpenCode looks for the session's agent in the new directory before it asks a plugin. So the run ends, and nothing works there with another agent.</summary>
    [Test]
    public async Task A_Move_Should_End_A_Run_Whose_Session_Has_An_Agent_Of_The_Application()
    {
        using var client = fixture.Server.CreateClient();
        var elsewhere = fixture.NewDirectory();
        await using var agent = With(client, fixture.NewDirectory(), hooks: null, (Lead, new()));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync(Script.Of([new Step("opencode_session_move", new { directory = elsewhere })], [Script.Write("file.txt")])));

        await Assert.That(failure?.Message).Contains("Agent not found: \"own-lead\"");
        await Assert.That(await OpenCodeFixture.ReadAsync(elsewhere, "file.txt")).IsNull();
    }

    /// <summary>
    /// OpenCode then loads the bridge again, too, and the new copy has no rules before the run's next step. The other session asks at that
    /// moment. It does not ask while OpenCode is still loading: when that happens, the time decides.
    /// </summary>
    [Test]
    public async Task A_Plugin_That_Is_Installed_During_The_Run_Should_Change_Nothing()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        var folder = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(folder, "own-guide/SKILL.md", $"---\ndescription: {mark}\n---\nGUIDE");
        var server = await McpProgram.WriteAsync(fixture, directory, "shop");
        var other = new ConcurrentQueue<string>();
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null);
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                if (call.Tool != "write") { return; }
                if (other.IsEmpty)
                {
                    // OpenCode registers everything again that comes after a new plugin, and its name comes before the bridge's.
                    await OpenCodeFixture.WriteAsync(directory, ".opencode/plugins/a-new-one/index.ts", "export default { id: 'a-new-one', setup: async () => {} }");
                    var list = new PluginListRequest { Location = new LocationSelector { Directory = directory } };
                    while (!(await client.Plugins.ListPluginsAsync(list, cancellationToken: token)).Plugins.Any(plugin => plugin.Id == "a-new-one" && plugin.State is PluginStateActive)) { await Task.Yield(); }
                }

                other.Enqueue(OpenCodeFixture.Results(await person.RunAsync("by a person " + Script.Of([Start("own-helper", Script.Write("person.txt")), new Step("skill", new { id = "own-guide" }), .. McpProgram.Everything]), cancellationToken: token)));
            },
        }, more: options =>
        {
            options.InstallBridge = true;
            options.Skills = [folder];
            (options.McpServersPerSession, options.McpServers) = (true, new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["shop"] = server });
            options.Agents = new Dictionary<string, ConfigAgent>(StringComparer.Ordinal) { ["own-helper"] = new() { Mode = ConfigAgentMode.Subagent, Description = mark }, [Lead] = new() };
            options.Agent = Lead;
        });

        var response = await agent.RunAsync("by the run " + Script.Of([Script.Write("file.txt")], [Script.Write("next.txt")], [Start("own-helper", Script.Write("helper.txt")), new Step("skill", new { id = "own-guide" }), .. McpProgram.Everything]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "helper.txt")).IsEqualTo("written");
        await Assert.That(OpenCodeFixture.Results(response)).Contains("GUIDE").And.Contains("PONG-OF-shop");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "person.txt")).IsNull();
        await Assert.That(string.Join('\n', other)).DoesNotContain("GUIDE").And.DoesNotContain("-OF-shop");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("by a person", StringComparison.Ordinal) && request.Contains(mark, StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>OpenCode keeps the name of the agent in the session, also when nobody has that agent any more.</summary>
    [Test]
    public async Task A_Session_Should_Get_Its_Agent_In_Every_Run_And_Have_None_Between_Them()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null);
        await using var agent = With(client, directory, hooks: null, (Lead, new()));
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await agent.RunAsync("Hello", session);
        await agent.RunAsync(Script.Of([Script.Write("second.txt")]), session);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await person.RunAsync("Hello", await person.CreateSessionAsync(session.SessionId!))); // It has run.

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsEqualTo("written");
        await Assert.That(failure?.Message).Contains("Agent not found: \"own-lead\"");
    }

    private static OpenCodeAgent Named(OpenCodeClient client, string directory, string system, OpenCodeHooks? hooks = null) =>
        With(client, directory, hooks, ("own-shared", new() { Mode = ConfigAgentMode.Subagent, System = "SYSTEM " + system }));

    /// <summary>An application with agents of its own. The one that is called <see cref="Lead"/> is the session's.</summary>
    private static OpenCodeAgent With(OpenCodeClient client, string directory, OpenCodeHooks? hooks, params (string Id, ConfigAgent Agent)[] agents) =>
        OpenCodeFixture.Agent(client, directory, hooks, more: options =>
        {
            options.Agents = agents.ToDictionary(agent => agent.Id, agent => agent.Agent, StringComparer.Ordinal);
            if (options.Agents.ContainsKey(Lead)) { options.Agent = Lead; }
        });

    private static Step Start(string agent, params Step[] steps) => new("subagent", new { agent, description = "a part", prompt = Script.Of(steps) });
}
