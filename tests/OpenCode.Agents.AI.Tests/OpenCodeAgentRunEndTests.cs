using NSubstitute;
using OpenCode.Agents.AI.Forms;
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
        await _fake.Session.DidNotReceive().InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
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
    public async Task RunAsync_Should_Wait_For_The_Notice_Of_A_Cancelled_Job()
    {
        var listed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable OPENCODE001 // The SDK marks its job list as experimental.
        _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var first = listed.TrySetResult(true);
            return new ExperimentalJobListResponse { Status = 200, Jobs = first ? [TurnEvents.ShellJob("shell", FakeOpenCode.SessionId, 2, JobStatus.Cancelled)] : [] };
        });
#pragma warning restore OPENCODE001
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("waiting"), TurnEvents.Succeeded()]);
        await using var agent = Agent();

        var run = agent.RunAsync("hello");
        await listed.Task;
        // Only gives a run that does not wait the time to end. One that waits is still here after any delay.
        await Task.WhenAny(run, Task.Delay(TimeSpan.FromMilliseconds(100)));
        foreach (var current in new[] { TurnEvents.Enqueued("notice"), TurnEvents.Delivered("notice"), TurnEvents.Text("CANCELLED", assistantMessageId: "msg_answer"), TurnEvents.Succeeded() })
        {
            _fake.Emit(current);
        }

        await Assert.That((await run).Messages[^1].Text).IsEqualTo("CANCELLED");
    }

    [Test]
    public async Task RunAsync_Should_Return_The_Answer_When_Only_An_Earlier_Turn_Failed()
    {
        _fake.OnPrompt(prompt => [TurnEvents.Failed("earlier turn"), TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()]);
        await using var agent = Agent();

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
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
            StoredOpenAtTen(prompt, TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Succeeded));
            return [TurnEvents.Connected(),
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
    private OpenCodeAgent Agent(TimeSpan? inboxGrace = null) => new(_fake.Client) { InboxGrace = inboxGrace ?? TimeSpan.FromHours(1) };

    private static async Task AssertRunFailsAsync(OpenCodeAgent agent, string expected)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await agent.RunAsync("hello"));
        await Assert.That(failure?.Message).IsEqualTo(expected);
    }

    private void QueuedInbox() =>
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInboxListResponse { Status = 200, Inbox = [TurnEvents.QueuedWake("queued", FakeOpenCode.SessionId)] });

    private void Stored(IReadOnlyList<ISessionMessageInfo> newestFirst) =>
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Page(newestFirst));

    /// <summary>The first read finds the prompt's turn open since time 10, and the later ones find its end.</summary>
    private void StoredOpenAtTen(SessionPromptRequest prompt, SessionMessageIdle end)
    {
        var user = TurnEvents.StoredUser(prompt.Id.Value!) with { Time = new SessionMessageUserTime { Created = 10 } };
        var reads = 0;
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Page(++reads == 1 ? [user] : [end, user]));
    }

    private static SessionMessageListResponse Page(IReadOnlyList<ISessionMessageInfo> newestFirst) =>
        new() { Status = 200, Messages = newestFirst, Cursor = new ListCursor() };

    private string PromptId() => _fake.Session.ReceivedCalls().Select(call => call.GetArguments()[0]).OfType<SessionPromptRequest>().Single().Id.Value!;
}
