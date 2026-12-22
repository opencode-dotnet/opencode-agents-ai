using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Threading.Channels;
using NSubstitute;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Telemetry;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Turns;

public sealed class BackgroundJobsTests
{
    private readonly FakeOpenCode _fake = new();
    private readonly List<string> _trace = [];

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task HasPendingAsync_Should_Select_This_Prompts_Jobs_And_Remember_Their_Sessions(bool declined)
    {
        _fake.AddSession("old_child", FakeOpenCode.SessionId);
        _fake.AddSession("child_boundary", FakeOpenCode.SessionId);
        _fake.AddSession("nested_owner", FakeOpenCode.SessionId);
        _fake.AddSession("child_nested", "nested_owner");
        var queries = new List<(string? SessionId, bool? Descendants, object? Kind, object? Status)>();
#pragma warning disable OPENCODE001 // The experimental job-list API supplies the selected snapshots.
        var boundary = TurnEvents.SubagentJob("boundary", FakeOpenCode.SessionId, "child_boundary", 100, JobStatus.Cancelled);
        _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var query = call.Arg<ExperimentalJobListRequest>();
                queries.Add((query.SessionId, query.Descendants, query.Kind, query.Status));
                return new ExperimentalJobListResponse
                {
                    Status = 200,
                    Jobs = declined ? [boundary] : [
                        TurnEvents.SubagentJob("old", FakeOpenCode.SessionId, "old_child", 99, JobStatus.Running), boundary,
                        TurnEvents.ShellJob("persistent", "old_child", 101, JobStatus.Running, persistent: true),
                        TurnEvents.SubagentJob("nested", "nested_owner", "child_nested", 101, JobStatus.Completed),
                        TurnEvents.ShellJob("shell", FakeOpenCode.SessionId, 101, JobStatus.Error),
                        TurnEvents.ImageJob("image", FakeOpenCode.SessionId, 101, JobStatus.Cancelled),
                    ],
                };
            });
#pragma warning restore OPENCODE001 // Experimental job-list arrangement ends here.
        var responder = Responder(new SessionPermissionReplyRequest { Decision = PermissionReply.Reject });
        if (declined)
        {
            await responder.RespondAsync(TurnEvents.PendingPermission("per_child", "child_boundary"), CancellationToken.None);
        }

        TraceInboxes(FakeOpenCode.SessionId, "old_child", "child_boundary", "nested_owner", "child_nested");
        await using var jobs = Jobs(responder);
        await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(_trace).IsEmpty();
        await Assert.That(queries.Count).IsEqualTo(1);
        var query = queries[0];
        await Assert.That(query.SessionId).IsEqualTo(FakeOpenCode.SessionId);
        await Assert.That(query.Descendants).IsTrue();
        await Assert.That(query.Kind).IsNull();
        await Assert.That(query.Status).IsNull();
        _fake.Jobs([]);

        await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsFalse();

        string[] expected = declined
            ? ["inbox:ses_test", "inbox:child_boundary"]
            : ["inbox:ses_test", "inbox:child_boundary", "inbox:nested_owner", "inbox:child_nested"];
        await Assert.That(_trace).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("running")]
    [Arguments("cancelled")]
    [Arguments("nested")]
    [Arguments("shell")]
    [Arguments("image")]
    [Arguments("other")]
    [Arguments("restart")]
    [Arguments("root-start")]
    public async Task ReadAsync_Should_Keep_Listed_Work_Pending_After_A_Message_Less_Reject(string scenario)
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        _fake.AddSession("grandchild", "child");
        _fake.AddSession("other", FakeOpenCode.SessionId);
        var decline = new SessionPermissionReplyRequest { Decision = PermissionReply.Reject };
        var once = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, (request, _) => new(request.Id == "decline" ? decline : once));
        await responder.RespondAsync(TurnEvents.PendingPermission("decline", "child"), CancellationToken.None);
        TraceQueries();
        ListJobs(_ => scenario switch
        {
            "nested" => [TurnEvents.SubagentJob("nested", "child", "grandchild", 100, JobStatus.Running)],
            "shell" => [TurnEvents.ShellJob("shell", "child", 100, JobStatus.Running)],
            "image" => [TurnEvents.ImageJob("image", "child", 100, JobStatus.Running)],
            "other" => [TurnEvents.SubagentJob("other", FakeOpenCode.SessionId, "other", 100, JobStatus.Running)],
            _ => [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, scenario == "cancelled" ? JobStatus.Cancelled : JobStatus.Running)],
        });
        TraceInboxes("child");
        if (scenario == "restart")
        {
            _fake.Emit(TurnEvents.ExecutionStarted("child"));
        }
        else if (scenario == "root-start")
        {
            _fake.Emit(TurnEvents.ExecutionStarted(FakeOpenCode.SessionId));
        }

        // Finite input is the test-level cancellation guard: retained rows fail at the EOF oracle, never a clock.
        _fake.Emit(TurnEvents.PermissionAsked("checkpoint"));
        _fake.EndBus();
        var error = await WaitOutcomeAsync(responder);

        await Assert.That(error?.Message).IsEqualTo(BackgroundJobs.StreamEndedMessage);
        await Assert.That(_trace).IsEquivalentTo(["jobs:1"], CollectionOrdering.Matching);
        await child.Received(1).ReplyToPermissionAsync("decline", decline, OpenCodeRequestOptions.NoThrow, CancellationToken.None);
        await _fake.Session.Received(1).ReplyToPermissionAsync("checkpoint", once, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task HasPendingAsync_Should_Check_Job_Then_Inbox_Then_Active()
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var foreign = _fake.AddSession("foreign", parentId: null);
        await using var jobs = Jobs(Responder());
        var cycle = 0;
#pragma warning disable OPENCODE001 // The experimental job-list API supplies each stage's snapshot.
        _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _trace.Add("jobs");
                cycle++;
                return new ExperimentalJobListResponse
                {
                    Status = 200,
                    Jobs = cycle == 1 ? [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, JobStatus.Running)] : [],
                };
            });
#pragma warning restore OPENCODE001 // Experimental job-list arrangement ends here.
        TraceInboxes(FakeOpenCode.SessionId, "child");
        child.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _trace.Add("inbox:child");
            return new SessionInboxListResponse { Status = 200, Inbox = cycle == 2 ? [TurnEvents.QueuedWake("wake", "child")] : [] };
        });
        TraceActive(() => cycle == 3 ? Active("foreign", "child") : Active("foreign"));

        await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsTrue();
        await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsFalse();

        await Assert.That(_trace).IsEquivalentTo([
            "jobs", "jobs", "inbox:ses_test", "inbox:child",
            "jobs", "inbox:ses_test", "inbox:child", "active",
            "jobs", "inbox:ses_test", "inbox:child", "active",
        ], CollectionOrdering.Matching);
        await child.Received(1).GetAsync(null, CancellationToken.None);
        await foreign.Received(1).GetAsync(null, CancellationToken.None);
        await _fake.Session.DidNotReceive().ReplyToPermissionAsync(Arg.Any<string>(), Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments("jobs")]
    [Arguments("inbox")]
    [Arguments("active")]
    public async Task HasPendingAsync_Should_Surface_Query_Failures(string stage)
    {
        var failure = new OpenCodeTransportException(stage + " failed");
        TraceQueries();
        if (stage == "jobs")
        {
#pragma warning disable OPENCODE001 // ExperimentalClient.ListJobsAsync returns the controlled query failure.
            _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(_ => { _trace.Add("jobs"); return Task.FromException<ExperimentalJobListResponse>(failure); });
#pragma warning restore OPENCODE001 // ExperimentalClient.ListJobsAsync arrangement ends here.
        }
        else if (stage == "inbox")
        {
            _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(_ => { _trace.Add("inbox:ses_test"); return Task.FromException<SessionInboxListResponse>(failure); });
        }
        else
        {
            _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(_ => { _trace.Add("active"); return Task.FromException<SessionActiveResponse>(failure); });
        }

        await using var jobs = Jobs(Responder());
        var error = await Assert.ThrowsAsync<OpenCodeTransportException>(async () => await jobs.HasPendingAsync(CancellationToken.None));

        await Assert.That(error).IsSameReferenceAs(failure);
        string[] expected = stage switch { "jobs" => ["jobs"], "inbox" => ["jobs", "inbox:ses_test"], _ => ["jobs", "inbox:ses_test", "active"] };
        await Assert.That(_trace).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task HasPendingAsync_Should_Refuse_A_Job_Without_Selection_Fields()
    {
        _fake.Jobs([TurnEvents.UnknownJob("future")]);
        await using var jobs = Jobs(Responder());

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await jobs.HasPendingAsync(CancellationToken.None));

        await Assert.That(error?.Message).IsEqualTo("Background job kind 'future' does not expose the session and start time needed to determine completion.");
    }

    [Test]
    public async Task ReadAsync_Should_Not_Treat_A_Child_Start_As_A_Terminal_After_Reject()
    {
        _fake.AddSession("child", FakeOpenCode.SessionId);
        var events = Channel.CreateUnbounded<IEvent>();
        events.Writer.TryWrite(TurnEvents.Connected());
        var responder = Responder(new SessionPermissionReplyRequest { Decision = PermissionReply.Reject });
        await responder.RespondAsync(TurnEvents.PendingPermission("decline", "child"), CancellationToken.None);
        TraceQueries();
        ListJobs(_ =>
        {
            events.Writer.TryWrite(TurnEvents.ExecutionStarted("child"));
            events.Writer.TryComplete();
            return [];
        });

        await Assert.That(await WaitOutcomeAsync(responder, events.Reader, CancellationToken.None)).IsNull();
        await Assert.That(_trace).IsEquivalentTo(["jobs:1", "inbox:ses_test", "active"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReadAsync_Should_Recheck_A_Live_Decline_Until_The_Job_Disappears()
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        ListJobs(check => check == 1 ? [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, JobStatus.Cancelled)] : []);
        TraceInboxes(FakeOpenCode.SessionId, "child");
#pragma warning disable OPENCODE001 // ExperimentalSessionWaitResponse holds the root idle wait.
        var releases = new List<TaskCompletionSource<ExperimentalSessionWaitResponse>>();
#pragma warning restore OPENCODE001 // Experimental wait response declaration ends here.
        HoldIdleWait(entered, releases, trace: false);
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Reject };
        child.ReplyToPermissionAsync("decline", reply, Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _fake.Emit(TurnEvents.Interrupted(SessionExecutionInterruptedDataReason.User, "child"));
            _fake.Emit(TurnEvents.PermissionAsked("checkpoint"));
            return new SessionPermissionReplyResponse { Status = 204 };
        });
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, (request, _) =>
        {
            if (request.Id == "checkpoint")
            {
                ReleaseIdleWait(releases);
                return new(new SessionPermissionReplyRequest { Decision = PermissionReply.Once });
            }

            return new(reply);
        });
        var outcome = WaitOutcomeAsync(responder);
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            _fake.Emit(TurnEvents.PermissionAsked("decline", "child"));
            await Assert.That(await outcome).IsNull();
        }
        finally
        {
            ReleaseIdleWait(releases);
            _fake.EndBus();
            await outcome;
        }

        await child.Received(1).ReplyToPermissionAsync("decline", reply, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await Assert.That(_trace).IsEquivalentTo(["jobs:1", "jobs:2", "inbox:ses_test", "inbox:child"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(1)]
    [Arguments(2)]
    [Arguments(3)]
    [Arguments(4)]
    [Arguments(5)]
    [Arguments(6)]
    public async Task RunAsync_Should_Follow_A_Decline_From_The_Job_Through_The_Parent_Wake(int lastStage)
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Reject };
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.PermissionAsked("decline", "child"),
            TurnEvents.Text("original"), TurnEvents.Succeeded()], admittedAt: 100);
        var stage = 0;
        ListJobs(check =>
        {
            stage = check;
            if (check != 1) { return []; }
            Advance(TurnEvents.Interrupted(SessionExecutionInterruptedDataReason.User, "child"));
            return [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, JobStatus.Cancelled)];
        });
        TraceInboxes("child");
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _trace.Add("inbox:parent");
            if (stage == 4) { Advance(TurnEvents.Succeeded("child")); }
            return new SessionInboxListResponse { Status = 200, Inbox = stage == 4 ? [TurnEvents.QueuedWake("notice", FakeOpenCode.SessionId)] : [] };
        });
        ArrangeLocationSnapshot([TurnEvents.PendingPermission("decline", "child")]);
        TraceActive(() =>
        {
            if (stage == 2) { Advance(TurnEvents.Connected()); }
            if (stage == 3) { Advance(TurnEvents.Succeeded("child")); }
            if (stage is 2 or 3) { return Active("child"); }
            if (stage == 5)
            {
                _fake.Emit(TurnEvents.Enqueued("notice"));
                _fake.Emit(TurnEvents.Delivered("notice"));
                _fake.Emit(TurnEvents.TextStarted("msg_wake"));
                _fake.Emit(TurnEvents.Text("the wake's answer", assistantMessageId: "msg_wake"));
                Advance(TurnEvents.Succeeded());
                return Active(FakeOpenCode.SessionId);
            }
            if (stage == 6) { _fake.EndBus(); }
            return Active();
        });
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { OnPermissionRequest = (_, _) => new(reply) });

        // Cut the feed before each wake in turn: an early return must fail even if a buffered
        // terminal would otherwise force a recheck and conceal a missed pending signal.
        if (lastStage < 6)
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await agent.RunAsync("hello"));
            await Assert.That(error?.Message).IsEqualTo(BackgroundJobs.StreamEndedMessage);
        }
        else
        {
            var response = await agent.RunAsync("hello");
            await Assert.That(response.Messages.Select(message => message.Text).Where(text => text.Length != 0))
                .IsEquivalentTo(["original", "the wake's answer"], CollectionOrdering.Matching);
        }

        string[][] stages = [
            ["jobs:1"],
            ["jobs:2", "inbox:parent", "inbox:child", "active"],
            ["get-root-location", "location-list", "jobs:3", "inbox:parent", "inbox:child", "active"],
            ["jobs:4", "inbox:parent"],
            ["jobs:5", "inbox:parent", "inbox:child", "active"],
            ["jobs:6", "inbox:parent", "inbox:child", "active"],
        ];
        await Assert.That(_trace).IsEquivalentTo(stages.Take(lastStage).SelectMany(items => items), CollectionOrdering.Matching);
        await child.Received(1).ReplyToPermissionAsync("decline", reply, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        if (lastStage >= 3) { await AssertLocationSnapshotAsync(); }

        void Advance(IEvent wake)
        {
            if (stage == lastStage) { _fake.EndBus(); }
            else { _fake.Emit(wake); }
        }
    }

    [Test]
    [Arguments("running")]
    [Arguments("cancelled")]
    [Arguments("external")]
    public async Task ReadAsync_Should_Keep_Waiting_After_A_Reject_With_A_Message(string scenario)
    {
        _fake.AddSession("child", FakeOpenCode.SessionId);
        ListJobs(checks =>
            {
                if (checks == 1)
                {
                    _fake.Emit(TurnEvents.PermissionAsked("checkpoint"));
                }

                var status = scenario == "running" ? JobStatus.Running : JobStatus.Cancelled;
                return checks == 1 ? [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, status)] : [];
            });
        TraceInboxes(FakeOpenCode.SessionId, "child");
        var rejection = new SessionPermissionReplyRequest { Decision = PermissionReply.Reject, Message = "Continue without this action" };
        var checkpointReply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, async (request, _) =>
        {
            if (request.Id == "checkpoint")
            {
                await Assert.That(_trace).IsEquivalentTo(["jobs:1"], CollectionOrdering.Matching);
                if (scenario == "external")
                {
                    _fake.Emit(TurnEvents.Interrupted(SessionExecutionInterruptedDataReason.Shutdown, "child"));
                }
                else
                {
                    _fake.Emit(TurnEvents.Succeeded("child"));
                }
            }

            return request.Id == "checkpoint" ? checkpointReply : rejection;
        });
        if (scenario != "external")
        {
            await responder.RespondAsync(TurnEvents.PendingPermission("decline", "child"), CancellationToken.None);
        }

        var error = await WaitOutcomeAsync(responder);

        await Assert.That(error).IsNull();
        await Assert.That(_trace).IsEquivalentTo(["jobs:1", "jobs:2", "inbox:ses_test", "inbox:child"], CollectionOrdering.Matching);
        await _fake.Session.Received(1).ReplyToPermissionAsync("checkpoint", checkpointReply, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        if (scenario != "external")
        {
            await _fake.Sessions.GetSessionClient("child").Received(1).ReplyToPermissionAsync("decline", rejection, OpenCodeRequestOptions.NoThrow, CancellationToken.None);
        }
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task ReadAsync_Should_Answer_A_Late_Descendant_Ask_While_The_Root_Idle_Wait_Is_Pending(bool noCallback)
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var foreign = _fake.AddSession("foreign", parentId: null);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable OPENCODE001 // TaskCompletionSource<ExperimentalSessionWaitResponse> arranges the held root idle wait.
        var releases = new List<TaskCompletionSource<ExperimentalSessionWaitResponse>>();
#pragma warning restore OPENCODE001 // TaskCompletionSource<ExperimentalSessionWaitResponse> arrangement ends here.
        HoldIdleWait(entered, releases, trace: false);
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        child.ReplyToPermissionAsync("late", Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _fake.Emit(TurnEvents.Succeeded("child"));
                ReleaseIdleWait(releases);
                return new SessionPermissionReplyResponse { Status = 204 };
            });
        var outcome = WaitOutcomeAsync(noCallback ? Responder() : Responder(reply));
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            _fake.Emit(TurnEvents.PermissionAsked("foreign", "foreign"));
            _fake.Emit(TurnEvents.PermissionAsked("late", "child"));
            await Assert.That(await outcome).IsNull();
        }
        finally
        {
            ReleaseIdleWait(releases);
            _fake.EndBus();
            await outcome;
        }

        var actual = (SessionPermissionReplyRequest)child.ReceivedCalls().Single(call => call.GetMethodInfo().Name == nameof(SessionClient.ReplyToPermissionAsync)).GetArguments()[1]!; // The SDK requires a body.
        var expected = noCallback
            ? new SessionPermissionReplyRequest { Decision = PermissionReply.Reject, Message = PermissionResponder.NoHandlerMessage }
            : reply;
        await Assert.That(actual).IsEqualTo(expected);
        if (!noCallback)
        {
            await Assert.That(actual).IsSameReferenceAs(reply);
        }

        await foreign.DidNotReceive().ReplyToPermissionAsync(Arg.Any<string>(), Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ReadAsync_Should_Recheck_When_A_Job_Ends_During_The_Query()
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var info = await child.GetAsync();
        var querying = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var resolving = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable OPENCODE001 // ExperimentalJobListResponse supplies the gated query results.
        var queries = new List<TaskCompletionSource<ExperimentalJobListResponse>>();
        var pending = new ExperimentalJobListResponse { Status = 200, Jobs = [TurnEvents.ShellJob("job", FakeOpenCode.SessionId, 100, JobStatus.Running)] };
        var quiet = new ExperimentalJobListResponse { Status = 200, Jobs = [] };
#pragma warning restore OPENCODE001 // Experimental job-list response declarations end here.
        var lookups = new List<TaskCompletionSource<SessionResponse>>();
#pragma warning disable OPENCODE001 // TaskCompletionSource<ExperimentalJobListResponse> holds each actual query response.
        ListJobs(checks =>
            {
                var result = new TaskCompletionSource<ExperimentalJobListResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                queries.Add(result);
                if (checks > 1) { result.TrySetResult(quiet); }
                querying.TrySetResult(true);
                return result.Task;
            });
#pragma warning restore OPENCODE001 // TaskCompletionSource<ExperimentalJobListResponse> arrangement ends here.
        child.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var result = new TaskCompletionSource<SessionResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            lookups.Add(result);
            resolving.TrySetResult(true);
            return result.Task;
        });
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        await using var pump = EventPump.Start(_fake.Client.Events, CancellationToken.None);
        var outcome = WaitOutcomeAsync(Responder(reply), pump.Reader, CancellationToken.None);
        try
        {
            await Assert.That(await Task.WhenAny(querying.Task, outcome)).IsSameReferenceAs(querying.Task);
            _fake.Emit(TurnEvents.Succeeded("child"));
            queries[0].TrySetResult(pending);
            await Assert.That(await Task.WhenAny(resolving.Task, outcome)).IsSameReferenceAs(resolving.Task);
            _fake.Emit(TurnEvents.PermissionAsked("marker"));
            // The terminal has been read; readiness now proves the following marker is buffered.
            await Assert.That(await pump.Reader.WaitToReadAsync()).IsTrue();
            _fake.EndBus();
            foreach (var lookup in lookups) { lookup.TrySetResult(info); }
            await Assert.That(await outcome).IsNull();
        }
        finally
        {
            foreach (var lookup in lookups) { lookup.TrySetResult(info); }
            foreach (var query in queries) { query.TrySetResult(quiet); }
            _fake.EndBus();
            await outcome;
        }

        await Assert.That(_trace).IsEquivalentTo(["jobs:1", "jobs:2"], CollectionOrdering.Matching);
        await AssertMarkerReplyAsync(reply);
    }

    [Test]
    [Arguments(false, true, false)]
    [Arguments(true, false, false)]
    [Arguments(true, true, false)]
    [Arguments(false, false, true)]
    public async Task ReadAsync_Should_Not_Repeat_A_Check_Without_A_New_Terminal(bool duringQuery, bool secondTerminal, bool foreignOnly)
    {
        _fake.AddSession("child", FakeOpenCode.SessionId);
        _fake.AddSession("foreign", parentId: null);
        var t2 = false;
        ListJobs(checks =>
            {
                if (checks == 3 && !t2)
                {
                    throw new InvalidOperationException("A stale terminal authorized a third check.");
                }

                if (checks == 1 && duringQuery)
                {
                    _fake.Emit(TurnEvents.Succeeded("child"));
                }
                else if (checks == 1 && foreignOnly)
                {
                    _fake.Emit(TurnEvents.Succeeded("foreign"));
                }

                if (checks == (duringQuery ? 2 : 1))
                {
                    _fake.Emit(TurnEvents.PermissionAsked("marker"));
                }

                var quiet = checks == (duringQuery ? 3 : 2);
                return quiet ? [] : [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, JobStatus.Running)];
            });
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, async (_, _) =>
        {
            string[] checkpoint = duringQuery ? ["jobs:1", "jobs:2"] : ["jobs:1"];
            await Assert.That(_trace).IsEquivalentTo(checkpoint, CollectionOrdering.Matching);
            if (secondTerminal)
            {
                t2 = true;
                _fake.Emit(TurnEvents.Succeeded("child"));
            }

            _fake.EndBus();
            return reply;
        });

        var error = await WaitOutcomeAsync(responder);

        string[] expected = (foreignOnly, duringQuery, secondTerminal) switch
        {
            (true, _, _) => ["jobs:1"],
            (_, true, true) => ["jobs:1", "jobs:2", "jobs:3"],
            _ => ["jobs:1", "jobs:2"],
        };
        await Assert.That(_trace).IsEquivalentTo(expected, CollectionOrdering.Matching);
        if (secondTerminal)
        {
            await Assert.That(error).IsNull();
        }
        else
        {
            await Assert.That(error?.Message).IsEqualTo(BackgroundJobs.StreamEndedMessage);
        }

        await AssertMarkerReplyAsync(reply);
    }

    [Test]
    public async Task ReadAsync_Should_Wake_For_A_Remembered_Session_When_The_Ownership_Lookup_Failed()
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        _fake.AddSession("foreign", parentId: null);
        child.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionResponse>(new OpenCodeTransportException("ancestry unavailable")));
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        ListJobs(checks =>
            {
                if (checks == 1)
                {
                    _fake.Emit(TurnEvents.Succeeded("foreign"));
                    _fake.Emit(TurnEvents.PermissionAsked("checkpoint"));
                }

                return checks == 1 ? [TurnEvents.SubagentJob("job", FakeOpenCode.SessionId, "child", 100, JobStatus.Running)] : [];
            });
        var checkpoint = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, async (_, _) =>
        {
            await Assert.That(_trace).IsEquivalentTo(["jobs:1"], CollectionOrdering.Matching);
            _fake.Emit(TurnEvents.PermissionAsked("unowned", "child"));
            _fake.Emit(TurnEvents.Succeeded("child"));
            _fake.EndBus();
            return reply;
        });
        await Assert.That(await checkpoint.OwnsAsync("child", CancellationToken.None)).IsFalse();

        var error = await WaitOutcomeAsync(checkpoint);

        await Assert.That(error).IsNull();
        await Assert.That(_trace).IsEquivalentTo(["jobs:1", "jobs:2"], CollectionOrdering.Matching);
        await _fake.Session.Received(1).ReplyToPermissionAsync("checkpoint", reply, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await child.DidNotReceive().ReplyToPermissionAsync(Arg.Any<string>(), Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ReadAsync_Should_Cancel_And_Join_The_Idle_Wait_When_The_Callback_Cancels_The_Caller()
    {
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var joined = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelledInCallback = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var callbackReleases = new List<TaskCompletionSource<bool>>();
#pragma warning disable OPENCODE001 // TaskCompletionSource<ExperimentalSessionWaitResponse> holds the SDK idle wait.
        var waits = new List<TaskCompletionSource<ExperimentalSessionWaitResponse>>();
#pragma warning restore OPENCODE001 // TaskCompletionSource<ExperimentalSessionWaitResponse> declaration ends here.
        HoldCancellableIdleWait(entered, joined, waits);
        CancellationToken waitToken = default;
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, async (_, _) =>
        {
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            callbackReleases.Add(release);
            await cancellation.CancelOnWorkerAsync();
            cancelledInCallback.TrySetResult(waitToken.IsCancellationRequested);
            await release.Task;
            return reply;
        });
        // Keep the bus live so only caller-to-waiter cancellation can release the held SDK wait.
        await using var pump = EventPump.Start(_fake.Client.Events, CancellationToken.None);
        var outcome = WaitOutcomeAsync(responder, pump.Reader, cancellation.Token);
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            waitToken = await entered.Task;
            await Assert.That(joined.Task.IsCompleted).IsFalse();
            _fake.Emit(TurnEvents.PermissionAsked("marker"));
            await Assert.That(await Task.WhenAny(cancelledInCallback.Task, outcome)).IsSameReferenceAs(cancelledInCallback.Task);
            // The callback is still held, so the waiter's finally cannot cause this cancellation.
            await Assert.That(await cancelledInCallback.Task).IsTrue();
            await Assert.That(await Task.WhenAny(joined.Task, outcome)).IsSameReferenceAs(joined.Task);
            await Assert.That(joined.Task.Status).IsEqualTo(TaskStatus.RanToCompletion);
            foreach (var release in callbackReleases) { release.TrySetResult(true); }
            var error = (await Assert.That(await outcome).IsTypeOf<OperationCanceledException>())!; // The assertion proves cancellation exists.
            await Assert.That(error.CancellationToken).IsEqualTo(cancellation.Token);
        }
        finally
        {
            foreach (var release in callbackReleases) { release.TrySetResult(true); }
            await cancellation.CancelOnWorkerAsync();
            // Release the test-owned SDK gate after a failed pre-finally assertion too.
            foreach (var idle in waits) { idle.TrySetCanceled(waitToken); }
            await outcome;
        }

        await AssertMarkerReplyAsync(reply);
    }

    [Test]
    [Arguments("caller")]
    [Arguments("callback")]
    [Arguments("wait")]
    [Arguments("channel")]
    public async Task ReadAsync_Should_Cancel_And_Join_Its_Started_Tasks(string scenario)
    {
        using var cancellation = new CancellationTokenSource();
        var callerFailure = new OperationCanceledException("cancelled background query", cancellation.Token);
        var entered = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
#pragma warning disable OPENCODE001 // TaskCompletionSource<ExperimentalSessionWaitResponse> holds the SDK wait responses.
        var waits = new List<TaskCompletionSource<ExperimentalSessionWaitResponse>>();
#pragma warning restore OPENCODE001 // TaskCompletionSource<ExperimentalSessionWaitResponse> declaration ends here.
        var joined = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken waitToken = default;
        HoldCancellableIdleWait(entered, joined, waits);
        if (scenario == "caller")
        {
#pragma warning disable OPENCODE001 // ExperimentalClient.ListJobsAsync supplies a known caller-cancellation exception.
            _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns<Task<ExperimentalJobListResponse>>(async _ => { await cancellation.CancelOnWorkerAsync(); throw callerFailure; });
#pragma warning restore OPENCODE001 // ExperimentalClient.ListJobsAsync arrangement ends here.
        }
        var failure = new OpenCodeTransportException("controlled failure");
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, (request, _) =>
        {
            if (request.Id == "failure")
            {
                throw failure;
            }

            if (scenario == "caller") { ReleaseIdleWait(waits); }
            else if (scenario == "callback") { _fake.Emit(TurnEvents.PermissionAsked("failure")); }
            else if (scenario == "wait") { foreach (var idle in waits) { idle.TrySetException(failure); } }
            else { _fake.FailBus(failure); }
            return new(reply);
        });
        var outcome = WaitOutcomeAsync(responder, cancellation.Token);
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            waitToken = await entered.Task;
            _fake.Emit(TurnEvents.PermissionAsked("marker"));
            var error = await outcome;
            if (scenario == "caller")
            {
                var cancelled = (await Assert.That(error).IsTypeOf<OperationCanceledException>())!; // The type assertion proves cancellation exists.
                await Assert.That(cancelled.CancellationToken).IsEqualTo(cancellation.Token);
                await Assert.That(cancelled.InnerException).IsSameReferenceAs(callerFailure);
                await Assert.That(cancelled.Message).IsEqualTo(callerFailure.Message);
            }
            else
            {
                await Assert.That(error).IsSameReferenceAs(failure);
            }

            await Assert.That(joined.Task.Status).IsEqualTo(TaskStatus.RanToCompletion);
            await Assert.That(waitToken.IsCancellationRequested).IsTrue();
        }
        finally
        {
            await cancellation.CancelOnWorkerAsync();
            await outcome;
        }

        await AssertMarkerReplyAsync(reply);
    }

#pragma warning disable OPENCODE001 // ExperimentalSessionWaitResponse appears in the cancellable gate parameter declaration.
    private void HoldCancellableIdleWait(TaskCompletionSource<CancellationToken> entered, TaskCompletionSource<bool> joined,
        List<TaskCompletionSource<ExperimentalSessionWaitResponse>> waits)
#pragma warning restore OPENCODE001 // ExperimentalSessionWaitResponse parameter declaration ends here.
    {
#pragma warning disable OPENCODE001 // ExperimentalClient.WaitForSessionAsync arranges cancellation and settlement of the SDK wait.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(async call =>
            {
                var token = call.Arg<CancellationToken>();
                var idle = new TaskCompletionSource<ExperimentalSessionWaitResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                waits.Add(idle);
                using var registration = token.Register(() => idle.TrySetCanceled(token));
                entered.TrySetResult(token);
                try { return await idle.Task; }
                finally { joined.TrySetResult(true); }
            });
#pragma warning restore OPENCODE001 // ExperimentalClient.WaitForSessionAsync arrangement ends here.
    }

#pragma warning disable OPENCODE001 // ExperimentalSessionWaitResponse appears in the gate parameter declaration.
    private void HoldIdleWait(TaskCompletionSource<bool> entered, List<TaskCompletionSource<ExperimentalSessionWaitResponse>> releases, bool trace)
#pragma warning restore OPENCODE001 // ExperimentalSessionWaitResponse parameter declaration ends here.
    {
#pragma warning disable OPENCODE001 // ExperimentalClient.WaitForSessionAsync arranges each test-owned response gate.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                var release = new TaskCompletionSource<ExperimentalSessionWaitResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                releases.Add(release);
                if (releases.Count > 1) { release.TrySetResult(new ExperimentalSessionWaitResponse { Status = 204 }); }
                if (trace) { _trace.Add("wait"); }
                entered.TrySetResult(true);
                return release.Task;
            });
#pragma warning restore OPENCODE001 // ExperimentalClient.WaitForSessionAsync arrangement ends here.
    }

#pragma warning disable OPENCODE001 // ExperimentalSessionWaitResponse appears in the release parameter declaration.
    private static void ReleaseIdleWait(IEnumerable<TaskCompletionSource<ExperimentalSessionWaitResponse>> releases)
#pragma warning restore OPENCODE001 // ExperimentalSessionWaitResponse parameter declaration ends here.
    {
#pragma warning disable OPENCODE001 // ExperimentalSessionWaitResponse arranges successful releases for the test-owned gates.
        foreach (var release in releases) { release.TrySetResult(new ExperimentalSessionWaitResponse { Status = 204 }); }
#pragma warning restore OPENCODE001 // ExperimentalSessionWaitResponse arrangement ends here.
    }

    private void ListJobs(Func<int, IReadOnlyList<IJobInfo>> snapshot)
#pragma warning disable OPENCODE001 // ExperimentalJobListResponse wraps the synchronous snapshot for the asynchronous seam.
        => ListJobs(checks => Task.FromResult(new ExperimentalJobListResponse { Status = 200, Jobs = snapshot(checks) }));
#pragma warning restore OPENCODE001 // Experimental job-list response construction ends here.

#pragma warning disable OPENCODE001 // ExperimentalJobListResponse appears in the asynchronous snapshot parameter.
    private void ListJobs(Func<int, Task<ExperimentalJobListResponse>> snapshot)
#pragma warning restore OPENCODE001 // ExperimentalJobListResponse parameter declaration ends here.
    {
        var checks = 0;
#pragma warning disable OPENCODE001 // ExperimentalClient.ListJobsAsync arranges the traced asynchronous response.
        _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ =>
            {
                _trace.Add("jobs:" + (++checks).ToString(CultureInfo.InvariantCulture));
                return snapshot(checks);
            });
#pragma warning restore OPENCODE001 // ExperimentalClient.ListJobsAsync arrangement ends here.
    }

    private BackgroundJobs Jobs(PermissionResponder permissions, CancellationToken cancellationToken = default) =>
        new(_fake.Client, FakeOpenCode.SessionId, 100, permissions, cancellationToken);

    private async Task<Exception?> WaitOutcomeAsync(PermissionResponder permissions, CancellationToken cancellationToken = default)
    {
        await using var pump = EventPump.Start(_fake.Client.Events, cancellationToken);
        return await WaitOutcomeAsync(permissions, pump.Reader, cancellationToken);
    }

    private async Task<Exception?> WaitOutcomeAsync(PermissionResponder permissions, ChannelReader<IEvent> events, CancellationToken cancellationToken)
    {
        await using var jobs = Jobs(permissions, cancellationToken);
        return await WaitOutcomeAsync(jobs, permissions, events, cancellationToken);
    }

    /// <summary>Reads a run whose own turn has already ended, so only its background work is left.</summary>
    private async Task<Exception?> WaitOutcomeAsync(BackgroundJobs jobs, PermissionResponder permissions, ChannelReader<IEvent> events, CancellationToken cancellationToken)
    {
        const string promptId = "msg_prompt";
        var mapper = new TurnEventMapper("agent_test", promptId);
        var reader = new TurnReader(mapper, permissions, new TurnRefresh(_fake.Client, FakeOpenCode.SessionId, promptId, permissions, mapper),
            jobs, new RunCancellation(_fake.Client, FakeOpenCode.SessionId, promptId, 100), FakeOpenCode.SessionId, promptId, new RunTags(activity: null));
        _fake.StoredTurn(promptId);
        try
        {
            var initial = await events.ReadAsync(cancellationToken);
            await Assert.That(initial.Type).IsEqualTo("server.connected");
            await foreach (var _ in reader.ReadAsync(new EndedTurnReader(promptId, events), cancellationToken))
            {
                // Only how the run ends matters here.
            }
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }

    private sealed class EndedTurnReader(string promptId, ChannelReader<IEvent> events) : ChannelReader<IEvent>
    {
        private readonly Queue<IEvent> _turn = new([TurnEvents.Delivered(promptId), TurnEvents.Succeeded()]);

        public override bool TryRead([MaybeNullWhen(false)] out IEvent item)
        {
            if (_turn.Count == 0) { return events.TryRead(out item); }
            item = _turn.Dequeue();
            return true;
        }

        public override ValueTask<bool> WaitToReadAsync(CancellationToken cancellationToken = default) => events.WaitToReadAsync(cancellationToken);
    }

    [Test]
    [Arguments("idle")]
    [Arguments("channel")]
    [Arguments("jobs")]
    [Arguments("inbox")]
    [Arguments("active")]
    [Arguments("callback")]
    public async Task ReadAsync_Should_Reconcile_And_Recheck_After_A_Reconnect(string phase)
    {
        var events = Channel.CreateUnbounded<IEvent>();
        events.Writer.TryWrite(TurnEvents.Connected());
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var settled = false;
        var replyIds = new List<string>();
        var reply = new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        var responder = new PermissionResponder(_fake.Sessions, FakeOpenCode.SessionId, (request, _) =>
        {
            replyIds.Add(request.Id);
            if (request.Id == "phase") { EmitReconnectCheckpoint(events.Writer); }
            if (request.Id == "lost") { settled = true; }
            return new(reply);
        });
        await using var jobs = Jobs(responder);
        if (phase == "inbox")
        {
            _fake.Jobs([TurnEvents.SubagentJob("remember", FakeOpenCode.SessionId, "child", 100, JobStatus.Completed)]);
            await Assert.That(await jobs.HasPendingAsync(CancellationToken.None)).IsTrue();
        }
        TraceQueries();
        TraceInboxes("child");
        ArrangeLocationSnapshot([TurnEvents.PendingPermission("lost", "child")]);
        var checks = 0;
        ListJobs(_ =>
        {
            checks++;
            if (checks == 1 && phase == "jobs") { EmitReconnectCheckpoint(events.Writer); }
            if (checks == 1 && phase == "channel") { events.Writer.TryWrite(TurnEvents.PermissionAsked("phase")); }
            return !settled && phase is not "inbox" and not "active"
                ? [TurnEvents.ShellJob("pending", FakeOpenCode.SessionId, 100, JobStatus.Running)] : [];
        });
        if (phase == "inbox")
        {
            child.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
            {
                _trace.Add("inbox:child");
                if (checks == 1) { EmitReconnectCheckpoint(events.Writer); }
                return new SessionInboxListResponse { Status = 200, Inbox = settled ? [] : [TurnEvents.QueuedWake("wake", "child")] };
            });
        }
        if (phase == "active")
        {
            TraceActive(() =>
            {
                if (checks == 1) { EmitReconnectCheckpoint(events.Writer); }
                return settled ? Active() : Active("child");
            });
        }
        ArrangeReconnectIdle(phase, events.Writer);

        var error = await WaitOutcomeAsync(jobs, responder, events.Reader, CancellationToken.None);

        await Assert.That(error).IsNull();
        await Assert.That(checks).IsEqualTo(2);
        string[] expectedReplies = phase is "callback" or "channel" ? ["phase", "lost", "checkpoint"] : ["lost", "checkpoint"];
        await Assert.That(replyIds).IsEquivalentTo(expectedReplies, CollectionOrdering.Matching);
        await child.Received(1).ReplyToPermissionAsync("lost", reply, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await AssertLocationSnapshotAsync();
        await Assert.That(_trace.Where(item => item.StartsWith("jobs:", StringComparison.Ordinal)))
            .IsEquivalentTo(["jobs:1", "jobs:2"], CollectionOrdering.Matching);
    }

    private static void EmitReconnectCheckpoint(ChannelWriter<IEvent> events)
    {
        events.TryWrite(TurnEvents.Connected());
        events.TryWrite(TurnEvents.PermissionAsked("checkpoint"));
    }

    private void ArrangeReconnectIdle(string phase, ChannelWriter<IEvent> events)
    {
        var calls = 0;
#pragma warning disable OPENCODE001 // ExperimentalClient.WaitForSessionAsync and ExperimentalSessionWaitResponse arrange the idle entry and response gate.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            _trace.Add("wait");
            var idle = new TaskCompletionSource<ExperimentalSessionWaitResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var token = call.Arg<CancellationToken>();
            using var registration = token.Register(() => idle.TrySetCanceled(token));
            if (++calls > 1) { events.TryComplete(); }
            if (calls > 1 || phase is not "idle" and not "callback") { idle.TrySetResult(new ExperimentalSessionWaitResponse { Status = 204 }); }
            else
            {
                _fake.Session.ReplyToPermissionAsync("checkpoint", Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                    .Returns(_ => { idle.TrySetResult(new ExperimentalSessionWaitResponse { Status = 204 }); return new SessionPermissionReplyResponse { Status = 204 }; });
                if (phase == "idle") { EmitReconnectCheckpoint(events); }
                else { events.TryWrite(TurnEvents.PermissionAsked("phase")); }
            }
            return await idle.Task;
        });
#pragma warning restore OPENCODE001 // ExperimentalClient.WaitForSessionAsync and ExperimentalSessionWaitResponse arrangement ends here.
    }

    private void ArrangeLocationSnapshot(IReadOnlyList<PermissionRequest> requests)
    {
        _fake.Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _trace.Add("get-root-location");
            return new SessionResponse { Status = 200, Session = FakeOpenCode.SessionInfo(FakeOpenCode.SessionId, parentId: null) };
        });
        _fake.Permissions.ListRequestsAsync(Arg.Any<PermissionRequestListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _trace.Add("location-list");
            return new PermissionRequestListResponse { Status = 200, Requests = requests, Location = new LocationPublicRef { Directory = "test-directory" } };
        });
    }

    private async Task AssertLocationSnapshotAsync()
    {
        await _fake.Session.Received(1).GetAsync(null, Arg.Any<CancellationToken>());
        await _fake.Permissions.Received(1).ListRequestsAsync(Arg.Is<PermissionRequestListRequest>(request => request.Location != null && request.Location.Directory == "test-directory"), null, Arg.Any<CancellationToken>());
    }

    private async Task AssertMarkerReplyAsync(SessionPermissionReplyRequest reply) =>
        await _fake.Session.Received(1).ReplyToPermissionAsync("marker", reply, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());

    private PermissionResponder Responder(SessionPermissionReplyRequest? reply = null) => new(_fake.Sessions, FakeOpenCode.SessionId,
        reply is null ? null : (_, _) => new(reply));

    private void TraceInboxes(params string[] sessionIds)
    {
        foreach (var id in sessionIds)
        {
            _fake.Sessions.GetSessionClient(id).ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(_ => { _trace.Add("inbox:" + id); return new SessionInboxListResponse { Status = 200, Inbox = [] }; });
        }
    }

    private void TraceQueries()
    {
#pragma warning disable OPENCODE001 // ExperimentalClient.ListJobsAsync arranges the quiet job-list response.
        _fake.Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => { _trace.Add("jobs"); return new ExperimentalJobListResponse { Status = 200, Jobs = [] }; });
#pragma warning restore OPENCODE001 // ExperimentalClient.ListJobsAsync arrangement ends here.
        TraceInboxes(FakeOpenCode.SessionId);
        TraceActive(() => Active());
    }

    private void TraceActive(Func<Dictionary<string, SessionActive>> snapshot) =>
        _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => { _trace.Add("active"); return new SessionActiveResponse { Status = 200, Active = snapshot() }; });

    private static Dictionary<string, SessionActive> Active(params string[] ids) =>
        ids.ToDictionary(id => id, _ => new SessionActive { Type = "running" }, StringComparer.Ordinal);
}
