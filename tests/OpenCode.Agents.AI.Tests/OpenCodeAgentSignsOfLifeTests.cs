using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests;

/// <summary>After a reconnect, a run waits only for work that goes on. A server test shows a dead subagent.</summary>
public sealed class OpenCodeAgentSignsOfLifeTests : IDisposable
{
    private readonly FakeOpenCode _fake = new();
    private readonly RecordingLogger _logger = new();

    public void Dispose() => _logger.Dispose();

    /// <summary>A server that starts refuses the first look.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_Fail_When_The_Server_Does_Not_Go_On_With_The_Turn(bool queued)
    {
        _fake.OnPrompt(prompt =>
        {
            Stored(queued ? [] : [TurnEvents.StoredUser(prompt.Id.Value!)]);
            _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new SessionInboxListResponse { Status = 200, Inbox = [FakeOpenCode.Admission(prompt).Prompt] });
            return queued ? [TurnEvents.Connected()] : [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Connected()];
        });
        _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw new OpenCodeTransportException("not ready"), _ => new SessionActiveResponse { Status = 200, Active = Running() });
        await using var agent = Agent();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await agent.RunAsync("hello"));

        await Assert.That(failure?.Message).IsEqualTo(BackgroundJobs.TurnDiedMessage);
    }

    [Test]
    public async Task RunAsync_Should_Wait_For_A_Turn_That_Goes_On()
    {
        ISessionMessageInfo[] stored = [];
        _fake.OnPrompt(prompt =>
        {
            stored = [TurnEvents.StoredUser(prompt.Id.Value!)];
            Stored(stored);
            return [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Connected()];
        });
        _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _fake.Active(Running());
            Stored([TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredAssistant("msg_assistant", [new SessionMessageAssistantText { Text = "answer" }]), .. stored]);
            _fake.Emit(TurnEvents.TextStarted());
            _fake.Emit(TurnEvents.Text("answer"));
            _fake.Emit(TurnEvents.Succeeded());
            return new SessionActiveResponse { Status = 200, Active = Running(FakeOpenCode.SessionId) };
        });
        await using var agent = Agent();

        await Assert.That((await agent.RunAsync("hello")).Text).IsEqualTo("answer");
    }

    /// <summary>OpenCode lists a job when the search begins and once more. A search that finds no sign of life compares the two lists.</summary>
    [Test]
    [Arguments("shell", "dies")]
    [Arguments("shell", "goes on")]
    [Arguments("subagent", "goes on")]
    [Arguments("shell", "ends meanwhile")]
    public async Task RunAsync_Should_Give_Up_Only_A_Job_That_Is_Dead(string kind, string fate)
    {
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded(), TurnEvents.Connected()]);
        _fake.AddSession("child", FakeOpenCode.SessionId);
        IJobInfo job = kind == "shell" ? TurnEvents.ShellJob("job", FakeOpenCode.SessionId, 100, JobStatus.Running) : TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, JobStatus.Running);
        Shells(fate == "goes on" ? ["shell_test"] : []);
        _fake.Active(fate == "goes on" ? Running("child") : Running());
        var lists = 0;
        _fake.Jobs(() =>
        {
            if (fate == "dies") { return [job]; }
            if (++lists == 2)
            {
                _fake.Active(Running());
                _fake.Emit(TurnEvents.Succeeded(kind == "shell" ? FakeOpenCode.SessionId : "child"));
            }

            return lists == 1 || (lists == 2 && fate == "goes on") ? [job] : [];
        });
        await using var agent = Agent();

        await Assert.That((await agent.RunAsync("hello")).Text).IsEqualTo("answer");
        await Assert.That(_logger.Entries.Select(entry => entry.Message)).IsEquivalentTo(fate == "dies"
            ? ["The OpenCode server was started again and does not go on with the shell 'job' that the run had started in the background. The run does not wait for it."]
            : Array.Empty<string>());
    }

    private void Shells(params string[] ids) => _fake.Client.Shells.ListShellsAsync(Arg.Any<ShellListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new ShellListResponse
    {
        Status = 200,
        Location = new LocationPublicRef { Directory = "test-directory" },
        Shells = [.. ids.Select(id => new ShellInfo { Id = id, Status = ShellInfoStatus.Running, Command = "", Cwd = "", Shell = "", File = "", Metadata = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.Ordinal), Time = new ShellInfoTime { Started = 1 } })],
    });

    private void Stored(IReadOnlyList<ISessionMessageInfo> newestFirst) =>
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionMessageListResponse { Status = 200, Messages = newestFirst, Cursor = new ListCursor() });

    private static Dictionary<string, SessionActive> Running(params string[] ids) => ids.ToDictionary(id => id, _ => new SessionActive { Type = "running" }, StringComparer.Ordinal);

    /// <summary>All looks follow each other at once.</summary>
    private OpenCodeAgent Agent() => new(_fake.Client, loggerFactory: _logger) { LifeLimit = TimeSpan.Zero, InboxGrace = TimeSpan.Zero };
}
