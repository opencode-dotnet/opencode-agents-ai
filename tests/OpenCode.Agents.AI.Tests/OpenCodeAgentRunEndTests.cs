using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using NSubstitute;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Agents.AI.Forms;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests;

/// <summary>A run never waits for something that cannot come, and never ends before its answer.</summary>
public sealed class OpenCodeAgentRunEndTests
{
    private readonly FakeOpenCode _fake = new();

    [Test]
    [Arguments("failed", "Session error: no such agent")]
    [Arguments("interrupted", "Session error: the session was interrupted before it took the prompt.")]
    [Arguments("missed", "Session error: no such agent")]
    [Arguments("missed interruption", "Session error: the session was interrupted before it took the prompt.")]
    public async Task RunAsync_Should_Throw_And_Take_The_Prompt_Back_When_The_Session_Stops_Before_It(string end, string expected)
    {
        QueuedInbox();
        var error = new SessionStructuredError { Type = "agent", Message = "no such agent" };
        _fake.OnPrompt(_ => end switch
        {
            "failed" => [TurnEvents.Failed("no such agent")],
            "interrupted" => [TurnEvents.Interrupted(SessionExecutionInterruptedDataReason.User)],
            _ => [TurnEvents.Connected()],
        });
        Stored(end switch
        {
            "missed" => [TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Failed, error)],
            "missed interruption" => [TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Interrupted)],
            _ => [],
        });
        await using var agent = Agent(TimeSpan.Zero);

        await AssertRunFailsAsync(agent, expected);
        await _fake.Session.Received(1).CancelInboxAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await _fake.ReceivedNoInterruptAsync();
    }

    [Test]
    public async Task RunAsync_Should_Not_Wait_For_An_Earlier_Turns_Job_When_The_Session_Stops_Before_The_Prompt()
    {
        QueuedInbox();
        _fake.Jobs([TurnEvents.ShellJob("earlier", FakeOpenCode.SessionId, 2, JobStatus.Running)]);
        _fake.OnPrompt(_ => [TurnEvents.Failed("no such agent")]);
        Stored([]);
        await using var agent = Agent(TimeSpan.Zero);

        await Assert.ThrowsAsync<InvalidOperationException>(async () => await agent.RunAsync("hello"));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_Throw_When_Another_Client_Cancels_The_Queued_Prompt(bool missed)
    {
        _fake.OnPrompt(prompt => [missed ? TurnEvents.Connected() : TurnEvents.PromptCancelled(prompt.Id.Value!)]);
        Stored([]);
        await using var agent = Agent();

        await AssertRunFailsAsync(agent, "Session error: the prompt was cancelled before the session took it.");
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_End_When_Its_Last_Job_Is_Cancelled_Without_A_Notice(bool stillListed)
    {
        var running = TurnEvents.ShellJob("shell", FakeOpenCode.SessionId, 2, JobStatus.Running);
        var cancelled = running with { Status = JobStatus.Cancelled };
        var lists = 0;
#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++lists > 1) { return new ExperimentalJobListResponse { Status = 200, Jobs = stillListed ? [cancelled] : [] }; }
            _fake.Emit(TurnEvents.JobUpdated(cancelled));
            return new ExperimentalJobListResponse { Status = 200, Jobs = [running] };
        });
#pragma warning restore OPENCODE001
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()]);
        await using var agent = Agent(stillListed ? TimeSpan.Zero : null);

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
    }

    [Test]
    public async Task RunAsync_Should_End_When_A_Queued_Message_Starts_Nothing_While_Another_Session_Works()
    {
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _fake.Emit(TurnEvents.Text("other", "ses_other"));
            return new SessionInboxListResponse { Status = 200, Inbox = [TurnEvents.QueuedWake("queued", FakeOpenCode.SessionId)] };
        });
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()]);
        // Long enough for the other session's event to come first. When it does not, the run ends all the same.
        await using var agent = Agent(TimeSpan.FromMilliseconds(100));

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
    }

    [Test]
    [Arguments("mine", FakeOpenCode.SessionId, 2, "first|second")]
    [Arguments("of an earlier prompt", FakeOpenCode.SessionId, 0, "first")]
    [Arguments("of another session", "ses_other", 2, "first")]
    public async Task RunAsync_Should_Follow_A_Subagent_Whose_Job_Ended_During_The_Turn(string subagent, string ownerId, double started, string expected)
    {
        // The subagent reported, and the notice of its own shell made it work again. Its job is gone, so no list names it.
        var job = TurnEvents.SubagentJob("job", ownerId, "ses_child", started, JobStatus.Running);
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.JobUpdated(job), TurnEvents.JobUpdated(job with { Status = JobStatus.Completed }),
            TurnEvents.Text("first"), TurnEvents.Succeeded()]);
        var checks = 0;
        _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ => new SessionActiveResponse
        {
            Status = 200,
            Active = ++checks == 1 ? new(StringComparer.Ordinal) { ["ses_child"] = new SessionActive { Type = "running" } } : new Dictionary<string, SessionActive>(StringComparer.Ordinal),
        });
        // Only a run that knows the subagent reads its inbox, and then it waits for the second report.
        _fake.AddSession("ses_child", FakeOpenCode.SessionId).ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (checks == 0)
            {
                foreach (var item in new[] { TurnEvents.Enqueued("notice"), TurnEvents.Delivered("notice"), TurnEvents.Text("second", assistantMessageId: "msg_second"), TurnEvents.Succeeded() }) { _fake.Emit(item); }
            }
            return new SessionInboxListResponse { Status = 200, Inbox = [] };
        });
        await using var agent = Agent();

        var response = await agent.RunAsync("hello");

        await Assert.That(Texts(response)).IsEqualTo(expected).Because(subagent);
    }

    [Test]
    public async Task RunStreamingAsync_Should_Stop_A_Subagent_That_No_Job_List_Names()
    {
        var job = TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "ses_child", 2, JobStatus.Completed);
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.JobUpdated(job), TurnEvents.Text("first")]);
        _fake.Active(new Dictionary<string, SessionActive>(StringComparer.Ordinal) { ["ses_child"] = new() { Type = "running" } });
        var child = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        child.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _fake.Active(new Dictionary<string, SessionActive>(StringComparer.Ordinal));
            return new SessionInterruptResponse { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } };
        });
        await using var agent = Agent();

        await foreach (var update in agent.RunStreamingAsync("hello"))
        {
            if (update.Text == "first") { break; }
        }

        await child.Received(1).InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_Should_Keep_The_Order_When_A_Notice_Was_Queued_While_The_Connection_Was_Down()
    {
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer", assistantMessageId: "msg_answer"), TurnEvents.Succeeded(), TurnEvents.Connected()]);
        ISessionMessageInfo[] original = [TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded), Assistant("answer")];
        ISessionMessageInfo[] later = [TurnEvents.StoredIdle("idle_second", SessionMessageIdleOutcome.Succeeded), Assistant("second"), TurnEvents.StoredNotice("notice_second"),
            TurnEvents.StoredIdle("idle_first", SessionMessageIdleOutcome.Succeeded), Assistant("first"), TurnEvents.StoredNotice("notice_first"),
            TurnEvents.StoredIdle("idle_task", SessionMessageIdleOutcome.Succeeded), Assistant("task"), TurnEvents.StoredNotice("notice_task", "automation")];
        var reads = 0;
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => new SessionInboxListResponse
            {
                Status = 200,
                Inbox = reads == 0 ? [TurnEvents.QueuedWake("notice_task", FakeOpenCode.SessionId, "automation"), TurnEvents.QueuedWake("notice_first", FakeOpenCode.SessionId)] : [],
            });
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (++reads > 1) { return Page([.. later, .. original, TurnEvents.StoredUser(PromptId())]); }
            foreach (var item in new[] { TurnEvents.Delivered("notice_task"), TurnEvents.TextStarted(assistantMessageId: "msg_task"), TurnEvents.Text("task", assistantMessageId: "msg_task"), TurnEvents.Succeeded(),
                TurnEvents.Delivered("notice_first"), TurnEvents.TextStarted(assistantMessageId: "msg_first"), TurnEvents.Text("first", assistantMessageId: "msg_first"), TurnEvents.Succeeded(),
                TurnEvents.Enqueued("notice_second"), TurnEvents.Delivered("notice_second"), TurnEvents.TextStarted(assistantMessageId: "msg_second"), TurnEvents.Text("second", assistantMessageId: "msg_second"), TurnEvents.Succeeded() })
            {
                _fake.Emit(item);
            }
            return Page([.. original, TurnEvents.StoredUser(PromptId())]);
        });
        await using var agent = Agent();

        var response = await agent.RunAsync("hello");

        await Assert.That(Texts(response)).IsEqualTo("answer|first|second");

        static SessionMessageAssistant Assistant(string text) => TurnEvents.StoredAssistant("msg_" + text, [new SessionMessageAssistantText { Text = text }]);
    }

    [Test]
    public async Task RunAsync_Should_Not_Wait_For_The_Jobs_Of_A_Prompt_Whose_Failure_The_Final_Read_Finds()
    {
        // An earlier turn's failure starts the check, and the prompt's own turn fails before its events arrive.
        _fake.Emit(TurnEvents.Failed("earlier turn"));
        _fake.OnPrompt(_ => [], admittedAt: 1, events: Channel.CreateUnbounded<IEvent>().Writer);
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ => Page(
            [TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Failed, new SessionStructuredError { Type = "model", Message = "no credit" }), TurnEvents.StoredUser(PromptId())]));
        await using var agent = Agent();

        await AssertRunFailsAsync(agent, "Session error: no credit");
#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        await _fake.Experimental.DidNotReceive().ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
#pragma warning restore OPENCODE001
    }

    [Test]
    [Arguments("at once")]
    [Arguments("during the first read")]
    [Arguments("never")]
    public async Task RunAsync_Should_Return_The_Answer_When_Only_An_Earlier_Turn_Failed(string turnArrives)
    {
        var late = Channel.CreateUnbounded<IEvent>();
        _fake.Emit(TurnEvents.Failed("earlier turn"));
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()],
            admittedAt: 1, events: turnArrives == "at once" ? null : late.Writer);
        if (turnArrives == "during the first read") { ReleaseDuringTheFirstRead(late.Reader); }
        await using var agent = Agent();

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
    }

    [Test]
    public async Task RunAsync_Should_Count_A_Turn_Once_When_The_Stored_Messages_Have_It_Before_The_Stream()
    {
        var late = Channel.CreateUnbounded<IEvent>();
        _fake.Emit(TurnEvents.Failed("earlier turn"));
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Succeeded(), TurnEvents.Enqueued("notice"), TurnEvents.Delivered("notice"),
            TurnEvents.Succeeded(), TurnEvents.PermissionAsked("last")], admittedAt: 1, events: late.Writer);
        ReleaseDuringTheFirstRead(late.Reader);
        // The second check goes on once the run has taken the late events.
        var waits = 0;
#pragma warning disable OPENCODE001 // The SDK marks its wait for a session as experimental.
        var idle = new ExperimentalSessionWaitResponse { Status = 204 };
        var passed = new TaskCompletionSource<ExperimentalSessionWaitResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => ++waits > 1 ? passed.Task : Task.FromResult(idle));
#pragma warning restore OPENCODE001
        var reads = 0;
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            ISessionMessageInfo[] first = [TurnEvents.StoredIdle("idle_notice", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredNotice("notice"),
                TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredUser(PromptId())];
            // A whole turn ran while the second read was on its way, and the job that it started brings the answer.
            ISessionMessageInfo[] second = [TurnEvents.StoredIdle("idle_second", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredNotice("notice_second"), .. first];
            return Page(++reads switch
            {
                1 => first,
                2 => second,
                _ => [TurnEvents.StoredIdle("idle_third", SessionMessageIdleOutcome.Succeeded),
                    TurnEvents.StoredAssistant("third", [new SessionMessageAssistantText { Text = "answer" }]), TurnEvents.StoredNotice("notice_third"), .. second],
            });
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions
        {
            OnPermissionRequest = (_, _) =>
            {
                passed.TrySetResult(idle);
                return new(new SessionPermissionReplyRequest { Decision = PermissionReply.Once });
            },
        })
        {
            InboxGrace = TimeSpan.FromHours(1),
        };

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
    }

    [Test]
    public async Task RunStreamingAsync_Should_Return_Text_That_Only_Its_End_Carries_When_The_Turn_Fails()
    {
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.TextStarted(), TurnEvents.TextEnded("half an answer"), TurnEvents.Failed("no credit")]);
        await using var agent = Agent();
        var text = new List<string>();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var update in agent.RunStreamingAsync("hello")) { text.Add(update.Text); }
        });

        await Assert.That(failure?.Message).IsEqualTo("Session error: no credit");
        await Assert.That(string.Concat(text)).IsEqualTo("half an answer");
    }

    [Test]
    [Arguments("event", "ses_child")]
    [Arguments("admission", FakeOpenCode.SessionId)]
    [Arguments("reconnect", "ses_child")]
    public async Task RunAsync_Should_Cancel_A_Question_With_Feedback_And_Go_On(string source, string sessionId)
    {
        _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var form = TurnEvents.Form("form_question", question: true, sessionId);
        if (source == "admission") { _fake.PendingForm(form); }
        if (source == "reconnect") { _fake.PendingLocationForm(form); }
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), .. source switch
        {
            "event" => [TurnEvents.FormCreated(form)],
            "reconnect" => [TurnEvents.Connected()],
            _ => Array.Empty<IEvent>(),
        }, TurnEvents.Text("answer"), TurnEvents.Succeeded()]);
        if (source == "event")
        {
            // Somebody else was faster.
            _fake.Sessions.GetSessionClient(sessionId).CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(new SessionFormCancelResponse { Status = 409, IsError = true, Error = new FormAlreadySettledError { Id = "form_question", Message = "already settled" } });
        }
        await using var agent = Agent();

        await agent.RunAsync("hello");

        await _fake.Sessions.GetSessionClient(sessionId).Received(1).CancelFormAsync("form_question",
            Arg.Is<SessionFormCancelRequest>(request => request.Message == FormResponder.QuestionCancelledMessage), OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RunAsync_Should_Keep_Its_Hooks_Until_Its_Work_Has_Stopped(bool stops)
    {
        var bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        using var cancellation = new CancellationTokenSource();
        var interrupted = 0;
        _fake.Session.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            if (!bridge.Calls.Contains("unregister")) { interrupted++; }
            return stops ? new SessionInterruptResponse { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } } : throw new OpenCodeTransportException("no way through");
        });
        var registeredFirst = false;
        _fake.OnPrompt(prompt =>
        {
            registeredFirst = bridge.Registered is not null;
            StorePrompt(prompt);
            bridge.Ask("1", "tool.execute.before", new { tool = "shell", input = new { }, codemode = false, sessionID = FakeOpenCode.SessionId, agent = "a", messageID = "m", id = "c" });
            return [TurnEvents.Delivered(prompt.Id.Value!)];
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Hooks = new OpenCodeHooks { OnToolExecuteBefore = async (_, token) => { await cancellation.CancelOnWorkerAsync(); token.ThrowIfCancellationRequested(); } } });

        await Assert.ThrowsAsync<OperationCanceledException>(async () => await agent.RunAsync("hello", cancellationToken: cancellation.Token));

        await Assert.That(registeredFirst).IsTrue();
        await Assert.That(interrupted).IsEqualTo(1);
        await Assert.That(bridge.Unregistered?.GetProperty("keep").GetBoolean()).IsEqualTo(!stops);
    }

    /// <summary>OpenCode does not end a turn before its hook is answered, so the stop would wait for a callback that nobody ends.</summary>
    [Test]
    public async Task RunAsync_Should_Release_A_Waiting_Hook_Before_It_Stops_The_Session()
    {
        var bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        using var never = new SemaphoreSlim(0);
        var order = new ConcurrentQueue<string>();
        _fake.Session.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(async _ =>
        {
            await bridge.AnswerAsync();
            order.Enqueue("stopped");
            return new SessionInterruptResponse { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } };
        });
        _fake.OnPrompt(prompt =>
        {
            StorePrompt(prompt);
            bridge.Ask("1", "tool.execute.before", new { tool = "shell", input = new { }, codemode = false, sessionID = FakeOpenCode.SessionId, agent = "a", messageID = "m", id = "c" });
            return [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("part")];
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Hooks = new OpenCodeHooks { OnToolExecuteBefore = async (_, token) => await never.WaitAsync(token) } });

        await foreach (var update in agent.RunStreamingAsync("hello"))
        {
            if (update.Text.Length != 0) { break; }
        }

        await Assert.That(order).Count().IsEqualTo(1);
    }

    /// <summary>The prompt names a skill that only the bridge takes out, so the server refuses it where the bridge is not.</summary>
    [Test]
    [Arguments(true)]
    [Arguments(false)]
    public async Task RunAsync_Should_Fail_Before_The_Prompt_Where_The_Bridge_Is_Not(bool hooks)
    {
        var bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        _fake.OnPrompt(prompt =>
        {
            // The bridge does not have to answer any more: the caller gets the refusal all the same.
            bridge.Without.Add("test-directory");
            return prompt.Skills is [{ } proof] && proof.Id == $"opencode-agents-ai-bridge-1-{bridge.Registered?.GetProperty("registration").GetString()}"
                ? throw new OpenCodeApiException($"Skill not found: {proof.Id}", 400, new InvalidRequestError { Message = $"Skill not found: {proof.Id}", Field = "skills" }, null)
                : [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Succeeded()];
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Hooks = hooks ? new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default } : null });

        if (hooks) { await AssertRunFailsAsync(agent, HookConnection.ElsewhereText); }
        else { await agent.RunAsync("hello"); }

        await _fake.Session.DidNotReceive().InterruptAsync(null, null, Arg.Any<CancellationToken>());
    }

    /// <summary>The bridge does not see a move that somebody asks for from another directory, so the run looks where its session has landed.</summary>
    [Test]
    [Arguments("the session", true)]
    [Arguments("a subagent", true)]
    [Arguments("the session, while the stream was away", true)]
    [Arguments("a subagent, while the stream was away", true)]
    [Arguments("a deleted subagent, while the stream was away", false)]
    [Arguments("the session, to a place with the bridge", false)]
    [Arguments("another session", false)]
    [Arguments("the session, without hooks", false)]
    public async Task RunAsync_Should_Fail_When_Its_Session_Lands_Where_The_Bridge_Is_Not(string moved, bool fails)
    {
        var bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        _fake.Client.Plugins.Returns(bridge.Plugins);
        bridge.Without.Add("elsewhere");
        _fake.AddSession("child", FakeOpenCode.SessionId);
        _fake.AddSession("other", parentId: null);
        var session = moved switch { "a subagent" => "child", "another session" => "other", _ => FakeOpenCode.SessionId };
        var away = moved.EndsWith("while the stream was away", StringComparison.Ordinal);
        var directory = moved.EndsWith("with the bridge", StringComparison.Ordinal) ? "test-directory" : "elsewhere";
        _fake.OnPrompt(prompt =>
        {
            StorePrompt(prompt);
            if (moved == "the session, while the stream was away") { _fake.Relocate("elsewhere"); }
            if (moved == "a subagent, while the stream was away") { _fake.AddSession("child", FakeOpenCode.SessionId, "elsewhere"); }
            if (moved == "a deleted subagent, while the stream was away") { _fake.DeleteSession("child"); }
            var subagent = TurnEvents.JobUpdated(TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", double.MaxValue, JobStatus.Completed));
            return [TurnEvents.Delivered(prompt.Id.Value!), subagent, away ? TurnEvents.Connected() : TurnEvents.Moved(session, directory), TurnEvents.Succeeded()];
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Hooks = moved.EndsWith("without hooks", StringComparison.Ordinal) ? null : new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default } });

        if (fails)
        {
            await AssertRunFailsAsync(agent, HookConnection.MovedText);
            await _fake.Session.Received(1).InterruptAsync(null, null, Arg.Any<CancellationToken>());
        }
        else
        {
            await agent.RunAsync("hello");
        }
    }

    /// <summary>The event of a move comes only once, so a run that cannot find out whose session it was does not go on.</summary>
    [Test]
    public async Task RunAsync_Should_Fail_When_It_Cannot_Tell_Whose_Session_Was_Moved()
    {
        var bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        _fake.Client.Plugins.Returns(bridge.Plugins);
        _fake.AddSession("child", FakeOpenCode.SessionId).GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionResponse>(new OpenCodeTransportException("lookup failed")));
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Moved("child", "elsewhere"), TurnEvents.Succeeded()]);
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Hooks = new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default } });

        await Assert.That(async () => await agent.RunAsync("hello")).Throws<OpenCodeTransportException>();
    }

    [Test]
    public async Task RunAsync_Should_Fail_When_Its_Hooks_Are_Not_Asked_Any_More()
    {
        var bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        _fake.OnPrompt(prompt =>
        {
            StorePrompt(prompt);
            bridge.Lost = true;
            bridge.Ask("1", "tool.execute.before", new { });
            return [TurnEvents.Delivered(prompt.Id.Value!)];
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Hooks = new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default } });

        await AssertRunFailsAsync(agent, HookConnection.LostText);
        await _fake.Session.Received(1).InterruptAsync(null, null, Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments("event", true)]
    [Arguments("reconnect", true)]
    [Arguments("event of a workspace", false)]
    public async Task RunAsync_Should_Let_The_Callback_Answer_An_Mcp_Servers_Form(string source, bool answered)
    {
        var global = _fake.AddSession("global", parentId: null);
        _fake.Scripts(TurnEvents.CodeModeJob("job_1", FakeOpenCode.SessionId, started: 0));
        var form = TurnEvents.Form("frm_1", question: false, "global") with { Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["server"] = JsonSerializer.SerializeToElement("docs") } };
        if (source == "reconnect") { _fake.PendingLocationForm(form); }
        var location = new LocationRef { Directory = "test-directory", WorkspaceId = answered ? null : "wrk_1" };
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), source == "reconnect" ? TurnEvents.Connected() : TurnEvents.FormCreated(form) with { Location = location }, TurnEvents.Succeeded()]);
        var answer = new SessionFormReplyRequest { Answer = new Dictionary<string, FormValue>(StringComparer.Ordinal) };
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { OnFormRequest = (_, _) => new(answer) });

        await agent.RunAsync("hello");

        if (!answered) { await global.DidNotReceive().ReplyToFormAsync(Arg.Any<string>(), Arg.Any<SessionFormReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()); }
        await global.Received(answered ? 1 : 0).ReplyToFormAsync("frm_1", answer, Arg.Is<OpenCodeRequestOptions>(options => options.Location!.Directory == "test-directory"), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_Cancel_Any_Other_Form_And_Fail_The_Run(bool answered)
    {
        _fake.Session.CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(answered
            ? new SessionFormCancelResponse { Status = 409, IsError = true, Error = new FormAlreadySettledError { Id = "form_login", Message = "already settled" } }
            : new SessionFormCancelResponse { Status = 204 });
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.FormCreated(TurnEvents.Form("form_login", question: false))]);
        await using var agent = Agent();

        await AssertRunFailsAsync(agent, "Session error: cancelled a request for input that this run cannot answer: Which one?");
        await _fake.Session.Received(1).CancelFormAsync("form_login", null, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await _fake.Session.Received(1).InterruptAsync(null, null, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_Should_Fail_When_A_Question_Cannot_Be_Cancelled()
    {
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.FormCreated(TurnEvents.Form("form_question", question: true))]);
        _fake.Session.CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionFormCancelResponse { Status = 500, IsError = true });
        await using var agent = Agent();

        var failure = await Assert.ThrowsAsync<OpenCodeApiException>(async () => await agent.RunAsync("hello"));

        await Assert.That(failure?.Message).IsEqualTo("The cancellation of form 'form_question' failed with HTTP 500 (untyped).");
    }

    [Test]
    public async Task RunAsync_Should_Wait_For_A_Turn_That_The_Final_Read_Finds_Open()
    {
        var reads = 0;
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Succeeded()]);
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            ISessionMessageInfo[] original = [TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredUser(PromptId())];
            if (++reads == 1)
            {
                _fake.Emit(TurnEvents.Succeeded());
                return Page([TurnEvents.StoredNotice("notice"), .. original]);
            }
            return Page([TurnEvents.StoredIdle("idle_late", SessionMessageIdleOutcome.Succeeded),
                TurnEvents.StoredAssistant("late", [new SessionMessageAssistantText { Text = "late answer" }]), TurnEvents.StoredNotice("notice"), .. original]);
        });
        await using var agent = Agent();

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("late answer");
    }

    [Test]
    public async Task RunAsync_Should_Check_Again_When_A_Whole_Turn_Ran_During_The_Final_Read()
    {
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Succeeded()]);
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
            Page([TurnEvents.StoredIdle("idle_late", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredNotice("notice"),
                TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredUser(PromptId())]));
        await using var agent = Agent();

        await agent.RunAsync("hello");

#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        await _fake.Experimental.Received(2).ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
#pragma warning restore OPENCODE001
    }

    [Test]
    public async Task RunAsync_Should_Not_Wait_For_A_Queued_Item_That_Starts_No_Turn()
    {
        QueuedInbox();
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()]);
        await using var agent = Agent(TimeSpan.Zero);

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
    }

    [Test]
    public async Task RunAsync_Should_Report_The_First_Failure_When_A_Later_Query_Fails_Too()
    {
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionInboxListResponse>(new OpenCodeTransportException("later failure")));
        _fake.OnPrompt(_ => [TurnEvents.Failed("original failure")]);
        await using var agent = Agent();

        await AssertRunFailsAsync(agent, "Session error: original failure");
    }

    [Test]
    public async Task RunStreamingAsync_Should_Skip_Another_Prompts_Buffered_Events_When_The_Stored_Turn_Is_Already_Open()
    {
        _fake.OnPrompt(prompt =>
        {
            StoredOpenAtTen(prompt, TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredAssistant("msg_assistant", [new SessionMessageAssistantText { Text = "answer" }]));
            return [TurnEvents.Connected(),
                TurnEvents.TextStarted("msg_other") with { Created = 8 },
                (SessionTextDelta)TurnEvents.Text("another prompt's text", assistantMessageId: "msg_other") with { Created = 8 },
                (SessionExecutionFailed)TurnEvents.Failed("another prompt's failure") with { Created = 10 },
                (SessionInboxDelivered)TurnEvents.Delivered(prompt.Id.Value!) with { Created = 10 },
                TurnEvents.TextStarted() with { Created = 11 },
                (SessionTextDelta)TurnEvents.Text("answer") with { Created = 11 },
                (SessionExecutionSucceeded)TurnEvents.Succeeded() with { Created = 12 }];
        });
        await using var agent = Agent();

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Messages.Select(message => message.Text).Where(text => text.Length != 0)).IsEquivalentTo(["answer"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunAsync_Should_End_When_The_Turn_Ends_In_The_Millisecond_In_Which_The_Stored_Messages_Opened_It()
    {
        _fake.OnPrompt(prompt =>
        {
            StoredOpenAtTen(prompt, TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Failed, new SessionStructuredError { Type = "model", Message = "no credit" }));
            return [TurnEvents.Connected(), (SessionExecutionFailed)TurnEvents.Failed("no credit") with { Created = 10 }];
        });
        await using var agent = Agent();

        await AssertRunFailsAsync(agent, "Session error: no credit");
    }

    /// <summary>Without a grace of its own, a test that waits for one fails by its time limit.</summary>
    private OpenCodeAgent Agent(TimeSpan? inboxGrace = null) => new(_fake.Client) { InboxGrace = inboxGrace ?? TimeSpan.FromHours(1), LifeLimit = TimeSpan.FromHours(1) };

    private static string Texts(Microsoft.Agents.AI.AgentResponse response) =>
        string.Join('|', response.Messages.Select(message => message.Text).Where(text => text.Length != 0));

    private static async Task AssertRunFailsAsync(OpenCodeAgent agent, string expected)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await agent.RunAsync("hello"));
        await Assert.That(failure?.Message).IsEqualTo(expected);
    }

    /// <summary>The server is ahead of its stream: a turn's events reach the run only once it has asked for the stored messages.</summary>
    private void ReleaseDuringTheFirstRead(ChannelReader<IEvent> late) =>
        _fake.Session.When(session => session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()))
            .Do(_ => { while (late.TryRead(out var item)) { _fake.Emit(item); } });

    private void QueuedInbox() =>
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInboxListResponse { Status = 200, Inbox = [TurnEvents.QueuedWake("queued", FakeOpenCode.SessionId)] });

    private void Stored(IReadOnlyList<ISessionMessageInfo> newestFirst) =>
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Page(newestFirst));

    /// <summary>The first read finds the prompt's turn open since time 10, and the later ones find its end with its content. The run can read that before the turn's events.</summary>
    private void StoredOpenAtTen(SessionPromptRequest prompt, SessionMessageIdle end, params IReadOnlyList<ISessionMessageInfo> content)
    {
        var user = TurnEvents.StoredUser(prompt.Id.Value!) with { Time = new SessionMessageUserTime { Created = 10 } };
        var reads = 0;
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Page(++reads == 1 ? [user] : [end, .. content, user]));
    }

    private static SessionMessageListResponse Page(IReadOnlyList<ISessionMessageInfo> newestFirst) =>
        new() { Status = 200, Messages = newestFirst, Cursor = new ListCursor() };

    /// <summary>A run can end before it has read that the session took the prompt. The server knows it by then.</summary>
    private void StorePrompt(SessionPromptRequest prompt) =>
        _fake.Session.GetMessageAsync(prompt.Id.Value!, Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionMessageResponse { Status = 200, Message = TurnEvents.StoredUser(prompt.Id.Value!) });

    private string PromptId() => _fake.Session.ReceivedCalls().Select(call => call.GetArguments()[0]).OfType<SessionPromptRequest>().Single().Id.Value!;
}
