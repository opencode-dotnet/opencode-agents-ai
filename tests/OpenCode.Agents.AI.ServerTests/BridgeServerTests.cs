using System.Collections.Concurrent;
using System.Text.Json;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>How the bridge gets into a real OpenCode server, and what it does when the application is not there.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class BridgeServerTests(OpenCodeFixture fixture)
{
    private const string BridgeId = "opencode-agents-ai-bridge-1";
    private const string Installed = $".opencode/plugins/{BridgeId}/index.ts";

    [Test]
    public async Task A_Run_With_Hooks_Should_Fail_Without_The_Bridge()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, Refuse());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")])));

        await Assert.That(failure?.Message).Contains("need version 1 of this package's bridge");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
    }

    /// <summary>With this, OpenCode itself refuses the prompt of a run with hooks where no bridge is, and one that comes after its run has ended.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task OpenCode_Should_Refuse_A_Prompt_With_The_Bridges_Skill_Without_Its_Registration(bool bridge)
    {
        using var client = (bridge ? fixture.Server : fixture.Bare).CreateClient();
        var session = await client.Sessions.CreateSessionAsync(new SessionCreateRequest { Location = new LocationPublicRef { Directory = fixture.NewDirectory() } });
        var request = new SessionPromptRequest { Text = Script.Of([Script.Write("file.txt")]), Skills = [new PromptInputSkillAttachment { Id = "opencode-agents-ai-bridge-1-of-a-run-that-has-ended" }] };

        var refusal = await Assert.ThrowsAsync<OpenCodeApiException>(() => client.Sessions.GetSessionClient(session.Session.Id).PromptAsync(request));

        await Assert.That((refusal?.Error as InvalidRequestError)?.Field).IsEqualTo("skills");
    }

    [Test]
    public async Task InstallBridge_Should_Load_The_Bridge_In_A_Running_Server_Once()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();

        await RunRefusedAsync(client, directory);
        var file = OpenCodeFixture.FileSystem.FileInfo.New(OpenCodeFixture.FileSystem.Path.Combine(directory, Installed));
        var written = file.LastWriteTimeUtc;
        await RunRefusedAsync(client, directory);
        file.Refresh();

        await Assert.That(file.LastWriteTimeUtc).IsEqualTo(written);
    }

    [Test]
    public async Task InstallBridge_Should_Write_Nothing_When_The_Server_Has_The_Bridge()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();

        await RunRefusedAsync(client, directory);

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, Installed)).IsNull();
    }

    /// <summary>OpenCode's hooks belong to a directory, so the run looks where its session has landed.</summary>
    [Test]
    [Arguments("the model")]
    [Arguments("another session in the other directory")]
    [Arguments("another client")]
    [Arguments("another client, with the parent")]
    public async Task A_Run_Should_Fail_When_Its_Session_Is_Moved_Away_From_Outside(string by)
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        var elsewhere = fixture.NewDirectory();
        var parent = (await client.Sessions.CreateSessionAsync(new SessionCreateRequest { Location = new LocationPublicRef { Directory = directory } })).Session.Id;
        var session = (await client.Sessions.CreateSessionAsync(new SessionCreateRequest { ParentId = parent })).Session.Id;
        await using var other = OpenCodeFixture.Agent(client, elsewhere, hooks: null);
        await using var agent = OpenCodeFixture.Agent(client, directory, RefuseToWrite(async token =>
        {
            if (by == "the model") { return; }
            if (by == "another session in the other directory") { await other.RunAsync(Script.Of([new Step("opencode_session_move", new { sessionID = session, directory = elsewhere })]), cancellationToken: token); }
            else { await client.Sessions.GetSessionClient(by == "another client" ? session : parent).MoveAsync(new SessionMoveRequest { Directory = elsewhere }, cancellationToken: token); }
        }), more: options => options.InstallBridge = true);

        var continued = await agent.CreateSessionAsync(session);
        var first = by == "the model" ? new Step("opencode_session_move", new { directory = elsewhere }) : Script.Read("none.txt");
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync(Script.Of([first], [Script.Write("file.txt")]), continued));

        await Assert.That(failure?.Message).Contains("The session was moved to a directory where this package's bridge is not loaded");
    }

    [Test]
    public async Task A_Hook_That_Waits_Should_Survive_That_OpenCode_Loads_The_Bridge_Again()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        var asked = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                asked.Enqueue(call.Id);
                if (asked.Count > 1) { throw new OpenCodeToolException("Not here."); }
                const string answer = "return { problems:";
                var source = (await OpenCodeFixture.ReadAsync(directory, Installed))!; // The run has installed it.
                await Assert.That(source).Contains(answer);
                await OpenCodeFixture.WriteAsync(directory, Installed, OpenCodeFixture.Replace(source, answer, "return { changed: true, problems:"));
                bool changed;
                do { changed = await SaysChangedAsync(client, directory, token); }
                while (!changed);
            },
        }, more: options => options.InstallBridge = true);

        await agent.RunAsync(Script.Of([Script.Write("first.txt")], [Script.Write("second.txt")]));

        await Assert.That(asked).Count().IsEqualTo(2);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "first.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsNull();
    }

    [Test]
    [Arguments("next")]
    [Arguments("answer")]
    public async Task A_Lost_Response_Should_Not_Ask_A_Hook_Twice(string lost)
    {
        using var connection = Faulty();
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        var directory = fixture.NewDirectory();
        var asked = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = (call, _) =>
            {
                asked.Enqueue(call.Id);
                return default;
            },
        });
        connection.LoseResponseOf(lost);

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(connection.Lost).IsEqualTo(1);
        await Assert.That(asked).Count().IsEqualTo(1);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("written");
    }

    [Test]
    public async Task A_Registration_Whose_Answer_Got_Lost_Should_Not_Lock_The_Session()
    {
        using var connection = Faulty();
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, Refuse());
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        connection.LoseResponseOf("register");

        await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")]), session));
        await AssertFreeAsync(fixture.Server, directory, session.SessionId!); // The run has created it.

        await Assert.That(connection.Lost).IsEqualTo(1);
    }

    /// <summary>The bridge gives an application ten seconds, so each of these takes a little longer.</summary>
    [Test]
    [Arguments("while a hook waits")]
    [Arguments("while a hook after a tool waits")]
    [Arguments("between two tools")]
    [Arguments("while only a subagent works")]
    [Arguments("while a script works in the background")]
    [Arguments("the stop gets lost")]
    public async Task No_Tool_Should_Run_Unchecked_When_The_Application_Is_Gone(string when)
    {
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 }, GoneAfter = when is "between two tools" or "while only a subagent works" or "while a script works in the background" ? "answer" : null };
        // Only full_codemode has scripts in the background.
        var codeMode = when == "while a script works in the background";
        var server = codeMode ? fixture.Bare : fixture.Server;
        using var client = FaultyConnection.Connect(connection, server);
        using var healthy = server.CreateClient();
        using var stop = new CancellationTokenSource();
        var directory = fixture.NewDirectory();
        using var waits = new SemaphoreSlim(0);
        using var never = new SemaphoreSlim(0);
        async ValueTask Hook(CancellationToken token)
        {
            if (connection.GoneAfter is not null) { return; }
            if (when == "the stop gets lost") { connection.Blocked = "/interrupt"; }
            else { await connection.LeaveAsync(); }
            waits.Release();
            await never.WaitAsync(token);
        }

        // Without a hook before a tool, the next one is refused all the same.
        var hooks = when == "while a hook after a tool waits"
            ? new OpenCodeHooks { OnToolExecuteAfter = (_, token) => Hook(token) }
            : new OpenCodeHooks { OnToolExecuteBefore = (_, token) => Hook(token) };
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks, codeMode, options => options.InstallBridge = codeMode);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var prompt = when switch
        {
            "while only a subagent works" => Script.Of([Script.Subagent([Script.Write("second.txt")], [Script.Write("third.txt")])]),
            "while a script works in the background" => Script.Of([new Step("execute", new { code = TryToWrite("second.txt"), background = true })]),
            _ => Script.Of([Script.Write("first.txt")], [Script.Write("second.txt")], [Script.Write("third.txt")]),
        };
        var run = Task.Run(async () => await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(prompt, session, cancellationToken: stop.Token)), CancellationToken.None);
        if (when == "the stop gets lost")
        {
            await Assert.That(await waits.WaitAsync(OpenCodeFixture.HangGuard)).IsTrue();
            await Task.Run(stop.Cancel);
            await run;
        }
        else
        {
            await Assert.That(await connection.WaitUntilGoneAsync()).IsTrue();
        }

        await OpenCodeFixture.WaitUntilIdleAsync(healthy, directory);

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "first.txt")).IsEqualTo(when is "between two tools" or "while a hook after a tool waits" ? "written" : null);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "third.txt")).IsNull();

        // Somebody else can go on only in a fork, because something of the old run can still be there.
        await using var other = OpenCodeFixture.Agent(healthy, directory, hooks: null);
        var old = await other.CreateSessionAsync(session.SessionId!); // The run has created it.
        await other.RunAsync(Script.Of([Script.Write("other.txt")]), old);
        var fork = await healthy.Sessions.GetSessionClient(session.SessionId!).ForkAsync(); // As above.
        await other.RunAsync(Script.Of([Script.Write("fork.txt")]), await other.CreateSessionAsync(fork.Fork.Id));

        // The application can, and its hooks are asked for what is left of the old run, too.
        await using var next = OpenCodeFixture.Agent(healthy, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = (call, _) => call.Input.GetProperty("path").GetString() == "next.txt" ? default : throw new OpenCodeToolException("Not here."),
        });
        await next.RunAsync(Script.Of([Script.Write("next.txt")]), await next.CreateSessionAsync(session.SessionId!)); // As above.
        await other.RunAsync(Script.Of([Script.Write("later.txt")]), old);

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "other.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "fork.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "next.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "later.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsNull();

        await Task.Run(stop.Cancel);
        await run;
    }

    /// <summary>The hook can be there to take a secret out of each prompt.</summary>
    [Test]
    public async Task A_Session_Should_Take_No_Prompt_After_A_Crash_When_A_Hook_Was_Asked_About_It()
    {
        var directory = fixture.NewDirectory();
        var session = await CrashAsync(directory, "session.prompt");
        using var client = fixture.Server.CreateClient();
        await using var plain = OpenCodeFixture.Agent(client, directory, hooks: null);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => plain.RunAsync("Hello", session));
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnSessionPrompt = (_, _) => default });
        var response = await agent.RunAsync("Hello", session);

        await Assert.That(failure?.Message).StartsWith("The application that has hooks in this session does not answer");
        await Assert.That(response.Text).IsEqualTo("done");
    }

    /// <summary>These hooks refuse nothing while the application is there, so a crash must not lock the session.</summary>
    [Test]
    public async Task A_Session_Should_Stay_Free_After_A_Crash_When_Its_Hooks_Refuse_Nothing()
    {
        var directory = fixture.NewDirectory();
        var session = await CrashAsync(directory, "session.retry", "session.idle", "session.step");

        await AssertFreeAsync(fixture.Server, directory, session.SessionId!); // It has run once.
    }

    /// <summary>A failed turn ends the run at once, and OpenCode lets its scripts go on. Nobody would check them any more.</summary>
    [Test]
    public async Task A_Failed_Turn_Should_Not_Leave_A_Script_Without_Its_Hooks()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = (call, _) => call.Tool == "write" ? throw new OpenCodeToolException("Not here.") : default,
        }, codeMode: true, options => options.InstallBridge = true);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([new Step("execute", new { code = TryToWrite("second.txt"), background = true })], [Script.Failure]), session));
        await AssertFreeAsync(fixture.Bare, directory, session.SessionId!); // The run has created it.

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsNull();
    }

    /// <summary>An application went on in a subagent's session and crashed. Later the main session's run lets that subagent work again.</summary>
    [Test]
    [Arguments("without hooks", "tool")]
    [Arguments("with a hook for tools", "model")]
    public async Task A_Crash_In_A_Subagents_Session_Should_Not_Hide_The_Hooks_Of_The_Main_Session(string crashed, string asked)
    {
        using var connection = Faulty();
        connection.GoneAfter = "register";
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        using var healthy = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var folder = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(folder, "own-guide/SKILL.md", $"---\ndescription: {mark}\n---\nGUIDE");
        await using var first = OpenCodeFixture.Agent(healthy, directory, hooks: null);
        var session = (OpenCodeAgentSession)await first.CreateSessionAsync();
        await first.RunAsync(Script.Of([Script.Subagent([Script.Write("first.txt")])]), session);
        var child = (await healthy.Sessions.ListSessionsAsync(new SessionListRequest { ParentId = SessionParentFilter.Of(session.SessionId!) })).Sessions.Single().Id;
        await using var gone = OpenCodeFixture.Agent(client, directory, crashed == "without hooks" ? null : new OpenCodeHooks { OnToolExecuteAfter = (_, _) => default }, more: options => options.Skills = [folder]);
        await Assert.ThrowsAsync<Exception>(async () => await gone.RunAsync("Hello", await gone.CreateSessionAsync(child)));
        await fixture.WaitUntilGoneAsync(directory, "skill", mark); // The bridge takes it away when the application counts as gone.

        var sessions = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(healthy, directory, asked == "tool"
            ? new OpenCodeHooks { OnToolExecuteBefore = (call, _) => { sessions.Enqueue(call.SessionId); return default; } }
            : new OpenCodeHooks { OnSessionModelRequest = (request, _) => { sessions.Enqueue(request.SessionId); return default; } });
        await agent.RunAsync(Script.Of([new Step("subagent", new { agent = "general", description = "a part", sessionID = child, prompt = Script.Of([Script.Write("again.txt")]) })]), session);

        await Assert.That(sessions).Contains(child);
    }

    /// <summary>A sleeping laptop is no crash: the run is back, stops its work and releases the session.</summary>
    [Test]
    public async Task A_Connection_That_Comes_Back_Should_Leave_The_Session_Free()
    {
        using var connection = Faulty();
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, token) =>
            {
                // The application opens its next call while this hook runs.
                while (connection.Blocked is null && !connection.Listens)
                {
                    token.ThrowIfCancellationRequested();
                    await Task.Yield();
                }

                connection.Blocked = "/next";
            },
        });
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        // The open call still brings the second hook. The third one is not delivered, and the bridge refuses it after ten seconds.
        await agent.RunAsync(Script.Of([Script.Write("first.txt")], [Script.Write("second.txt")], [Script.Write("third.txt")]), session);
        await AssertFreeAsync(fixture.Server, directory, session.SessionId!); // The run has created it.

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "third.txt")).IsNull();
    }

    [Test]
    public async Task Nothing_Should_Run_After_A_Run_That_Was_Cancelled_While_A_Hook_Waits()
    {
        using var client = fixture.Server.CreateClient();
        using var never = new SemaphoreSlim(0);
        using var stop = new CancellationTokenSource();
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, token) =>
            {
                await Task.Run(stop.Cancel, CancellationToken.None);
                await never.WaitAsync(token);
            },
        });

        await Assert.ThrowsAsync<OperationCanceledException>(() => agent.RunAsync(Script.Of([Script.Write("first.txt")], [Script.Write("second.txt")]), cancellationToken: stop.Token));

        await OpenCodeFixture.WaitUntilIdleAsync(client, directory);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "first.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsNull();
    }

    /// <summary>OpenCode has no event for a plugin that it loads again, so the changed copy says it itself.</summary>
    private static async Task<bool> SaysChangedAsync(OpenCodeClient client, string directory, CancellationToken token)
    {
        try
        {
            var response = await CallAsync(client, directory, BridgeId, "hello", new { }, token);
            return response.Call.Output is { ValueKind: JsonValueKind.Object } output && output.TryGetProperty("changed", out _);
        }
        catch (OpenCodeApiException error) when (error.Status == 400)
        {
            return false;
        }
    }

    /// <summary>A session that has run once, and in which an application with these hooks was and is not heard of again.</summary>
    private async Task<OpenCodeAgentSession> CrashAsync(string directory, params string[] hooks)
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        await agent.RunAsync("Hello", session);
        var registration = Guid.NewGuid().ToString("N");
        await CallAsync(client, directory, BridgeId, "register", new { registration, session = session.SessionId, hooks });
        await CallAsync(client, directory, BridgeId, "unregister", new { registration, keep = true });
        return session;
    }

    private static Task<RpcCallResponse> CallAsync(OpenCodeClient client, string directory, string bridge, string method, object input, CancellationToken token = default) =>
        client.Rpc.CallAsync(bridge, method, new RpcCallRequest { Input = JsonSerializer.SerializeToElement(input), Location = new LocationSelector { Directory = directory } }, cancellationToken: token);

    /// <summary>A run that may install the bridge, and whose hook refuses to write the file.</summary>
    private static async Task RunRefusedAsync(OpenCodeClient client, string directory)
    {
        await using var agent = OpenCodeFixture.Agent(client, directory, Refuse(), more: options => options.InstallBridge = true);
        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
    }

    /// <summary>OpenCode lets a command stop itself and keeps what it printed so far.</summary>
    [Test]
    public async Task The_Output_Of_A_Command_That_Was_Stopped_Should_Not_Get_Past_The_Hook()
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        var directory = fixture.NewDirectory();
        var secret = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(directory, "file.txt", secret);
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnToolExecuteAfter = (_, _) => throw new OpenCodeToolException("Not for you.") });
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var run = Task.Run(async () => await Assert.ThrowsAsync<OperationCanceledException>(() => agent.RunAsync(
            Script.Of([new Step("shell", new { command = "cat file.txt; echo x > started.txt; sleep 60" })]), session, cancellationToken: stop.Token)), CancellationToken.None);
        await OpenCodeFixture.WaitForFileAsync(directory, "started.txt");
        await Task.Run(stop.Cancel);
        await run;

        await OpenCodeFixture.WaitUntilIdleAsync(client, directory);
        await Assert.That(await fixture.StoredAsync(session.SessionId!)).Contains("its error is withheld").And.DoesNotContain(secret); // The run has created the session.
    }

    /// <summary>A script that tries again and again.</summary>
    private string TryToWrite(string file) =>
        $"for (let i = 0; i < 5000; i++) {{ try {{ return await tools.write({{path: '{file}', content: 'x'}}) }} catch {{ await fetch('{fixture.EmptyPage}') }} }}";

    private static FaultyConnection Faulty() => new() { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 } };

    /// <summary>Somebody without the application goes on with the session.</summary>
    private static async Task AssertFreeAsync(OpenCodeServer server, string directory, string sessionId)
    {
        using var client = server.CreateClient();
        await using var other = OpenCodeFixture.Agent(client, directory, hooks: null);
        await other.RunAsync(Script.Of([Script.Write("other.txt")]), await other.CreateSessionAsync(sessionId));
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "other.txt")).IsEqualTo("written");
    }

    /// <summary>Hooks that refuse to write a file. Something happens to the session during any other tool.</summary>
    private static OpenCodeHooks RefuseToWrite(Func<CancellationToken, Task> during) => new()
    {
        OnToolExecuteBefore = async (call, token) =>
        {
            if (call.Tool == "write") { throw new OpenCodeToolException("Not here."); }
            await during(token);
        },
    };

    private static OpenCodeHooks Refuse() => new() { OnToolExecuteBefore = (_, _) => throw new OpenCodeToolException("Not here.") };
}
