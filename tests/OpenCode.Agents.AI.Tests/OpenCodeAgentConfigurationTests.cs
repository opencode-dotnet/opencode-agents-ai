using System.Text.Json;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Tools;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests;

#pragma warning disable OPENCODE001 // The SDK marks the call that adds an MCP server as experimental.
public sealed class OpenCodeAgentConfigurationTests : IDisposable
{
    private static readonly ModelRef Model = new() { Id = "model_test", ProviderId = "provider_test" };
    private static readonly McpLocalConfig Local = new() { Command = ["crates-server"] };
    private static readonly McpRemoteConfig Remote = new() { Url = "https://docs.example/mcp" };

    private readonly FakeOpenCode _fake = new();
    private readonly RecordingLogger _logger = new();

    public void Dispose() => _logger.Dispose();

    [Test]
    [Arguments(null)]
    [Arguments(FakeOpenCode.SessionId)]
    public async Task RunAsync_Should_Configure_The_Session_Before_The_Prompt_In_Every_Run(string? sessionId)
    {
        // The session's own directory counts for the servers. It is a worktree in the project of the option, so the session stays there.
        _fake.Location("/option", "project_test");
        _fake.Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionResponse { Status = 200, Session = FakeOpenCode.SessionInfo(FakeOpenCode.SessionId, parentId: null, "session-directory") });
        var trace = Trace();
        await using var agent = Agent(new OpenCodeAgentOptions
        {
            Agent = "review",
            Model = Model,
            Directory = "/option",
            Permissions = [new PermissionRule { Action = "webfetch", Resource = "*", Effect = PermissionEffect.Deny }],
            McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["crates"] = Local, ["docs"] = Remote },
        });
        var session = sessionId is null ? await agent.CreateSessionAsync() : await agent.CreateSessionAsync(sessionId);

        await agent.RunAsync("hello", session);
        _fake.Emit(TurnEvents.Connected());
        await agent.RunAsync("hello again", session);

        string[] run = ["agent review", "model " + Model, "add crates session-directory " + Local, "add docs session-directory " + Remote, "list session-directory", "rules webfetch", "prompt"];
        await Assert.That(trace).IsEquivalentTo([.. run, .. run], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("/repo", "/repo", "/repo", "project_other", 0, "")]
    [Arguments("/repo", "/repo/", "/repo", "project_other", 0, "")]
    [Arguments(@"C:\Repo", "c:/repo", @"c:\repo", "project_other", 0, "")]
    [Arguments(@"\\host\Repo", @"\\HOST\repo", @"\\HOST\repo", "project_other", 0, "")]
    [Arguments("/repo", "/worktree", "/worktree", "project_test", 0, "")]
    [Arguments("/repo", "/Repo", "/Repo", "project_other", 0, "move /Repo queue, wait, ")]
    [Arguments("/repo", "/other/", "/other", "project_other", 0, "move /other queue, wait, ")]
    // The turn that the move waited for was interrupted, so the move is still queued when the session is idle.
    [Arguments("/repo", "/other", "/other", "project_other", 1, "move /other queue, wait, move /other queue, wait, ")]
    public async Task RunAsync_Should_Move_A_Continued_Session_Only_To_Another_Project(string current, string option, string resolved, string projectId, int parked, string moves)
    {
        var trace = Trace();
        SessionIn(current, resolved, () => trace.Count(step => step == "wait") > parked);
        _fake.Location(resolved, projectId);
        await using var agent = Agent(new OpenCodeAgentOptions { Agent = "review", Directory = option });

        await agent.RunAsync("hello", await agent.CreateSessionAsync(FakeOpenCode.SessionId));

        await Assert.That(string.Join(", ", trace)).IsEqualTo(moves + "agent review, prompt");
        // An equal text needs no question.
        await _fake.Client.Received(option == current ? 0 : 1).GetLocationAsync(
            Arg.Is<LocationRequest>(request => request.Location!.Directory == option), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments("other", "The directory 'other' is not an absolute path on the server.", "")]
    [Arguments("/other", "Session error: the session stayed in '/repo' and did not move to '/other'.", "move /other queue, wait, move /other queue, wait")]
    public async Task RunAsync_Should_Not_Send_The_Prompt_When_The_Session_Cannot_Move(string option, string message, string moves)
    {
        var trace = Trace();
        SessionIn("/repo", option, () => false);
        _fake.Location(option, "project_other");
        await using var agent = Agent(new OpenCodeAgentOptions { Directory = option });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await agent.RunAsync("hello", await agent.CreateSessionAsync(FakeOpenCode.SessionId)));

        await Assert.That(error!.Message).IsEqualTo(message);
        await Assert.That(string.Join(", ", trace)).IsEqualTo(moves);
    }

    [Test]
    public async Task RunAsync_Should_Read_Events_Only_After_The_Work_That_A_Move_Waits_For()
    {
        // A form of that work, which somebody else answers, would fail this run.
        var trace = Trace();
        SessionIn("/repo", "/other", () => trace.Contains("wait", StringComparer.Ordinal));
        _fake.Location("/other", "project_other");
        _fake.Client.Events.When(events => events.SubscribeAsync(Arg.Any<EventSubscribeRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(_ => trace.Add("subscribe"));
        await using var agent = Agent(new OpenCodeAgentOptions { Directory = "/other" });

        await agent.RunAsync("hello", await agent.CreateSessionAsync(FakeOpenCode.SessionId));

        await Assert.That(string.Join(", ", trace)).IsEqualTo("move /other queue, wait, subscribe, prompt");
    }

    [Test]
    public async Task RunAsync_Should_Leave_The_Session_As_It_Is_When_An_Option_Is_Not_Set()
    {
        var trace = Trace();
        await using var agent = Agent(new OpenCodeAgentOptions { McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) });

        await agent.RunAsync("hello", await agent.CreateSessionAsync(FakeOpenCode.SessionId));

        await Assert.That(trace).IsEquivalentTo(["prompt"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("2.5.1")]
    [Arguments("1.18.0")]
    [Arguments("2.5.9-beta.1")]
    public async Task RunAsync_Should_Refuse_An_OpenCode_That_Is_Too_Old_Before_It_Creates_A_Session(string version)
    {
        _fake.Version(version);
        await using var agent = Agent(new OpenCodeAgentOptions());

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("hello"));

        await Assert.That(failure?.Message).IsEqualTo($"OpenCode {version} is too old for this package. It needs 2.6.0 or newer.");
        await _fake.Sessions.DidNotReceive().CreateSessionAsync(Arg.Any<SessionCreateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RunAsync_Should_Refuse_An_OpenCode_That_Does_Not_Know_The_Question(bool webPage)
    {
        _fake.NoVersion(webPage ? new OpenCodeTransportException("malformed success body", new JsonException()) : new OpenCodeApiException("not found", 404, null, null));
        await using var agent = Agent(new OpenCodeAgentOptions());

        await Assert.That((await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("hello")))?.Message).IsEqualTo("This OpenCode does not tell its version, like every one before 2.4.0. This package needs 2.6.0 or newer.");
    }

    [Test]
    [Arguments("2.6.0", null)]
    [Arguments("2.10.0", null)]
    [Arguments("3.0.0-beta.1", null)]
    [Arguments("0.0.0-dev-202612240500", "0.0.0-dev-202612240500")]
    [Arguments("a gateway that refuses the question", "unknown")]
    public async Task RunAsync_Should_Go_On_With_A_New_OpenCode_And_Warn_When_Nobody_Knows(string version, string? unknown)
    {
        if (unknown == "unknown") { _fake.NoVersion(new OpenCodeApiException("forbidden", 403, null, null)); }
        else { _fake.Version(version); }
        await using var agent = Agent(new OpenCodeAgentOptions());

        await agent.RunAsync("hello");

        string[] warnings = unknown is null ? [] : [$"The version of OpenCode is '{unknown}', so nobody knows whether it is new enough. This package needs 2.6.0 or newer."];
        await Assert.That(_logger.Entries.Select(entry => entry.Message)).IsEquivalentTo(warnings);
    }

    [Test]
    public async Task RunAsync_Should_Warn_And_Go_On_When_An_Mcp_Server_Is_Not_Usable()
    {
        _fake.McpStatuses(
        [
            new McpServer { Name = "crates", Status = new McpStatusFailed { Error = "Invalid MCP server URL: docs.example?key=secret" } },
            new McpServer { Name = "docs", Status = new McpStatusNeedsAuth { Error = "sign in first" }, IntegrationId = "mcp_1" },
            new McpServer { Name = "ready", Status = new McpStatusConnected() },
            new McpServer { Name = "CRATES", Status = new McpStatusFailed { Error = "another server for OpenCode" } },
            new McpServer { Name = "of-the-project", Status = new McpStatusFailed { Error = "not from this agent" } },
        ]);
        await using var agent = Agent(new OpenCodeAgentOptions
        {
            McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.OrdinalIgnoreCase) { ["crates"] = Local, ["docs"] = Remote, ["ready"] = Local },
        });
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()]);

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
        await Assert.That(_logger.Entries).IsEquivalentTo(
        [
            (LogLevel.Warning, "The MCP server 'crates' could not start, so the run goes on without its tools. OpenCode's list of MCP servers has the reason."),
            (LogLevel.Warning, "The MCP server 'docs' needs a sign-in, so the run goes on without its tools. OpenCode's list of MCP servers has the reason."),
        ], CollectionOrdering.Matching);
    }

    [Test]
    public async Task AddAsync_Should_Wait_For_The_Other_Servers_When_The_Sdk_Refuses_A_Name()
    {
        var added = new TaskCompletionSource<ExperimentalMcpAddResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fake.Experimental.AddMcpServerAsync("docs", Arg.Any<ExperimentalMcpAddRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(added.Task);
        _fake.Experimental.When(client => client.AddMcpServerAsync("..", Arg.Any<ExperimentalMcpAddRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(_ => throw new NotSupportedException("a name with dots"));

        var adding = McpServerSetup.AddAsync(_fake.Client, FakeOpenCode.SessionId,
            new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["docs"] = Remote, [".."] = Local }, _logger.CreateLogger("test"), CancellationToken.None);

        // The fake answers everything else at once, so only the open request can hold the setup back.
        await Assert.That(adding.IsCompleted).IsFalse();
        added.SetResult(new ExperimentalMcpAddResponse { Status = 204 });
        await Task.WhenAny(adding);
        await Assert.That(adding.Exception?.InnerException).IsTypeOf<NotSupportedException>();
    }

    /// <summary>When the answer is lost, OpenCode can have the prompt. Without the application's rules, its turn could then do what they deny.</summary>
    [Test]
    [Arguments(null, "webfetch")]
    [Arguments(502, "webfetch")]
    [Arguments(400, "")]
    public async Task RunAsync_Should_Take_Its_Rules_Back_Only_When_OpenCode_Refused_The_Prompt(int? status, string left)
    {
        var rules = "none";
        _fake.Session.When(session => session.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(call => rules = string.Join(' ', call.Arg<SessionUpdateRequest>().Permissions.Value!.Select(rule => rule.Action)));
        _fake.Session.PromptAsync(Arg.Any<SessionPromptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionPromptResponse>(status is { } code ? new OpenCodeApiException("failed", code, error: null, rawBody: null) : new OpenCodeTransportException("lost")));
        await using var agent = Agent(new OpenCodeAgentOptions { Permissions = [new PermissionRule { Action = "webfetch", Resource = "*", Effect = PermissionEffect.Deny }] });

        await Assert.That(async () => await agent.RunAsync("hello")).Throws<OpenCodeException>();

        await Assert.That(rules).IsEqualTo(left);
    }

    private void SessionIn(string directory, string destination, Func<bool> moved) =>
        _fake.Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ => new SessionResponse
        {
            Status = 200,
            Session = FakeOpenCode.SessionInfo(FakeOpenCode.SessionId, parentId: null, moved() ? destination : directory),
        });

    private OpenCodeAgent Agent(OpenCodeAgentOptions options) => new(_fake.Client, options, loggerFactory: _logger);

    /// <summary>The calls that configure a session, and the prompt, in their order.</summary>
    private List<string> Trace()
    {
        var trace = new List<string>();
        _fake.Session.When(session => session.SwitchAgentAsync(Arg.Any<SessionSwitchAgentRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(call => trace.Add("agent " + call.Arg<SessionSwitchAgentRequest>().Agent));
        _fake.Session.When(session => session.SwitchModelAsync(Arg.Any<SessionSwitchModelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(call => trace.Add("model " + call.Arg<SessionSwitchModelRequest>().Model));
        _fake.Experimental.When(client => client.AddMcpServerAsync(Arg.Any<string>(), Arg.Any<ExperimentalMcpAddRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())).Do(call =>
        {
            var request = call.Arg<ExperimentalMcpAddRequest>();
            trace.Add($"add {call.Arg<string>()} {request.Location?.Directory} {request.Config}");
        });
        _fake.McpServers.When(servers => servers.ListMcpServersAsync(Arg.Any<McpListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(call => trace.Add("list " + call.Arg<McpListRequest>().Location?.Directory));
        _fake.Session.When(session => session.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(call => trace.Add("rules " + string.Join(' ', call.Arg<SessionUpdateRequest>().Permissions.Value!.Select(rule => rule.Action))));
        _fake.Session.When(session => session.MoveAsync(Arg.Any<SessionMoveRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(call => trace.Add($"move {call.Arg<SessionMoveRequest>().Directory} {call.Arg<SessionMoveRequest>().Delivery.Value}"));
        // The run also waits for the session after its turn; only the wait before the prompt is part of the configuration.
        _fake.Experimental.When(client => client.WaitForSessionAsync(FakeOpenCode.SessionId, Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(_ => { if (!trace.Contains("prompt", StringComparer.Ordinal)) { trace.Add("wait"); } });
        _fake.OnPrompt(prompt =>
        {
            trace.Add("prompt");
            return [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Succeeded()];
        });
        return trace;
    }
}
#pragma warning restore OPENCODE001
