using System.Text.Json;
using NSubstitute;
using NSubstitute.Core;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Permissions;

public sealed class PermissionResponderTests
{
    private static readonly LocationSelector Location = new() { Directory = "test-directory" };

    private readonly FakeOpenCode _fake = new();

    [Test]
    public async Task RespondAsync_Should_Reject_With_The_No_Handler_Message_When_There_Is_No_Callback()
    {
        var responder = _fake.Responder(onPermissionRequest: null);

        await responder.RespondAsync(Request(), CancellationToken.None);

        var calls = Replies(_fake.Session);
        await Assert.That(calls.Length).IsEqualTo(1);
        await Assert.That(calls[0].GetArguments()[0]).IsEqualTo("per_1");
        var reply = (SessionPermissionReplyRequest)calls[0].GetArguments()[1]!; // The SDK signature requires a reply body.
        await Assert.That(reply.Decision).IsEqualTo(PermissionReply.Reject);
        await Assert.That(reply.Message.IsSet).IsTrue();
        const string expected = "No permission handler is configured, so the request was rejected. Continue without this action.";
        await Assert.That(reply.Message.Value).IsEqualTo(expected);
        await Assert.That(PermissionResponder.NoHandlerMessage).IsEqualTo(expected);
    }

    [Test]
    [Arguments("absent")]
    [Arguments("null")]
    [Arguments("feedback")]
    public async Task RespondAsync_Should_Pass_The_Callbacks_Reply_Unchanged(string message)
    {
        var reply = Reply(message);
        var responder = _fake.Responder((_, _) => new(reply));
        using var cancellation = new CancellationTokenSource();

        await responder.RespondAsync(Request(), cancellation.Token);

        var call = Replies(_fake.Session).Single();
        await Assert.That(call.GetArguments()[1]).IsSameReferenceAs(reply);
        await _fake.Session.Received(1).ReplyToPermissionAsync("per_1", reply, OpenCodeRequestOptions.NoThrow, cancellation.Token);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["per_1"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RespondAsync_Should_Reject_Then_Rethrow_When_The_Callback_Throws()
    {
        var request = Request(sessionId: "ses_child");
        var client = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var failure = new InvalidOperationException("callback failed");
        var entered = new TaskCompletionSource<SessionPermissionReplyRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releases = new List<TaskCompletionSource<SessionPermissionReplyResponse>>();
        client.ReplyToPermissionAsync(Arg.Any<string>(), Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var release = new TaskCompletionSource<SessionPermissionReplyResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                releases.Add(release);
                entered.TrySetResult(call.Arg<SessionPermissionReplyRequest>());
                return release.Task;
            });
        var responder = _fake.Responder((_, _) => throw failure);

        var outcome = CaptureFailureAsync(() => responder.RespondAsync(request, CancellationToken.None).AsTask());
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            await Assert.That(outcome.IsCompleted).IsFalse();
            var rejection = await entered.Task;
            await Assert.That(rejection.Decision).IsEqualTo(PermissionReply.Reject);
            await Assert.That(rejection.Message.IsSet).IsFalse();
        }
        finally
        {
            foreach (var release in releases)
            {
                release.TrySetResult(new SessionPermissionReplyResponse { Status = 204 });
            }

            await outcome;
        }

        await Assert.That(await outcome).IsSameReferenceAs(failure);
        await Assert.That(ReplyIds(client)).IsEquivalentTo(["per_1"], CollectionOrdering.Matching);
        await Assert.That(((CancellationToken)Replies(client).Single().GetArguments()[3]!).CanBeCanceled).IsTrue(); // The SDK's token parameter.
        await Assert.That(Replies(_fake.Session)).IsEmpty();
    }

    [Test]
    [Arguments("untyped-404", "HTTP 404 (untyped)")]
    [Arguments("api", "HTTP 401 (UnauthorizedError)")]
    [Arguments("session-not-found", "HTTP 404 (SessionNotFoundError)")]
    [Arguments("unknown-500", "HTTP 500 (FuturePermissionError)")]
    [Arguments("untyped-500", "HTTP 500 (untyped)")]
    public async Task RespondAsync_Should_Surface_An_Error_Response_Without_Retrying(string kind, string expected)
    {
        var response = ReplyError(kind, "per_1");
        _fake.Session.ReplyToPermissionAsync("per_1", Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(response);
        var responder = _fake.Responder((_, _) => new(Reply("absent")));

        var error = await Assert.ThrowsAsync<OpenCodeApiException>(async () => await responder.RespondAsync(Request(), CancellationToken.None));
        await responder.RespondAsync(Request(), CancellationToken.None);

        await Assert.That(error?.Message).IsEqualTo($"The permission reply for request 'per_1' failed with {expected}.");
        await Assert.That(error?.Status).IsEqualTo(response.Status);
        await Assert.That(error?.Error).IsSameReferenceAs(response.Error);
        await Assert.That(error?.RawBody).IsEqualTo(response.RawBody);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["per_1"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RespondAsync_Should_Answer_Later_When_The_First_Ownership_Lookup_Fails()
    {
        var child = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var found = await child.GetAsync();
        child.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<SessionResponse>(new OpenCodeTransportException("lookup failed")), _ => Task.FromResult(found));
        var responder = _fake.Responder(onPermissionRequest: null);

        await responder.RespondAsync(Request(sessionId: "ses_child"), CancellationToken.None);
        await Assert.That(Replies(child)).IsEmpty();
        await responder.RespondAsync(Request(sessionId: "ses_child"), CancellationToken.None);

        await Assert.That(ReplyIds(child)).IsEquivalentTo(["per_1"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RespondAsync_Should_Reject_Then_Propagate_Cancellation_When_The_Callback_Is_Cancelled()
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new OperationCanceledException(cancellation.Token);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var tokens = new List<CancellationToken>();
        var target = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var responder = _fake.Responder(async (_, token) =>
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            tokens.Add(token);
            using var registration = token.Register(() => cancelled.TrySetResult(true));
            entered.TrySetResult(true);
            await cancelled.Task;
            throw failure;
        });

        var outcome = CaptureFailureAsync(() => responder.RespondAsync(Request(sessionId: "ses_child"), cancellation.Token).AsTask());
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            await cancellation.CancelOnWorkerAsync();
            await Assert.That(await outcome).IsSameReferenceAs(failure);
        }
        finally
        {
            await cancellation.CancelOnWorkerAsync();
            await outcome;
        }

        await Assert.That(tokens).IsEquivalentTo([cancellation.Token], CollectionOrdering.Matching);
        await target.Received(1).ReplyToPermissionAsync("per_1", Arg.Any<SessionPermissionReplyRequest>(), OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        var call = Replies(target).Single();
        var reply = (SessionPermissionReplyRequest)call.GetArguments()[1]!; // The SDK signature requires a body.
        await Assert.That(reply.Decision).IsEqualTo(PermissionReply.Reject);
        await Assert.That(reply.Message.IsSet).IsFalse();
        await Assert.That(((CancellationToken)call.GetArguments()[3]!).IsCancellationRequested).IsFalse(); // The SDK signature requires the token value.
        await Assert.That(Replies(_fake.Session)).IsEmpty();
    }

    [Test]
    public async Task RespondAsync_Should_Preserve_Both_Failures_When_Callback_Rejection_Fails()
    {
        using var cancellation = new CancellationTokenSource();
        var callbackFailure = new OperationCanceledException(cancellation.Token);
        await cancellation.CancelOnWorkerAsync();

        var replyFailure = new OpenCodeTransportException("rejection failed");
        FailReply(_fake.Session, "per_1", replyFailure);
        var responder = _fake.Responder((_, _) => throw callbackFailure);

        var error = await Assert.ThrowsAsync<AggregateException>(async () => await responder.RespondAsync(Request(), cancellation.Token));

        await Assert.That(error!.InnerExceptions).Count().IsEqualTo(2); // ThrowsAsync proves the aggregate exists.
        await Assert.That(error.InnerExceptions[0]).IsSameReferenceAs(callbackFailure);
        await Assert.That(error.InnerExceptions[1]).IsSameReferenceAs(replyFailure);
        await _fake.Session.Received(1).ReplyToPermissionAsync("per_1", Arg.Is<SessionPermissionReplyRequest>(reply => reply.Decision == PermissionReply.Reject && !reply.Message.IsSet), OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await Assert.That(Replies(_fake.Session).Length).IsEqualTo(1);
    }

    [Test]
    public async Task RespondAsync_Should_Propagate_Non_Sdk_Lookup_Failures_Without_Caching()
    {
        var child = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var failure = new ObjectDisposedException("session client");
        child.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionResponse>(failure));
        var responder = _fake.Responder(onPermissionRequest: null);
        var request = Request(sessionId: "ses_child");

        var failures = new List<Exception?>();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            failures.Add(await CaptureFailureAsync(() => responder.RespondAsync(request, CancellationToken.None).AsTask()));
        }

        await Assert.That(failures[0]).IsSameReferenceAs(failure);
        await Assert.That(failures[1]).IsSameReferenceAs(failure);
        await child.Received(2).GetAsync(null, CancellationToken.None);
        await Assert.That(Replies(child)).IsEmpty();
    }

    [Test]
    public async Task RespondAsync_Should_Reject_When_The_Callback_Returns_No_Reply()
    {
        var target = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var request = Request(sessionId: "ses_child");
        var responder = _fake.Responder((_, _) => new ValueTask<SessionPermissionReplyRequest>((SessionPermissionReplyRequest)null!)); // Deliberately violates the callback's non-null contract.
        using var cancellation = new CancellationTokenSource();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await responder.RespondAsync(request, cancellation.Token));

        await Assert.That(error?.Message).IsEqualTo("The permission callback returned no reply.");
        await target.Received(1).ReplyToPermissionAsync("per_1", Arg.Any<SessionPermissionReplyRequest>(), OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        var call = Replies(target).Single();
        var rejection = (SessionPermissionReplyRequest)call.GetArguments()[1]!; // The SDK signature requires a reply body.
        await Assert.That(rejection.Decision).IsEqualTo(PermissionReply.Reject);
        await Assert.That(rejection.Message.IsSet).IsFalse();
        await Assert.That(Replies(_fake.Session)).IsEmpty();
    }

    [Test]
    public async Task RespondAsync_Should_Rethrow_The_Callback_Failure_When_Its_Rejection_Is_Not_Found()
    {
        var target = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var request = Request(sessionId: "ses_child");
        target.ReplyToPermissionAsync("per_1", Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(ReplyError("not-found", "per_1"));
        var failure = new InvalidOperationException("callback failed");
        var responder = _fake.Responder((_, _) => throw failure);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await responder.RespondAsync(request, CancellationToken.None));

        await Assert.That(error).IsSameReferenceAs(failure);
        await target.Received(1).ReplyToPermissionAsync("per_1", Arg.Is<SessionPermissionReplyRequest>(reply => reply.Decision == PermissionReply.Reject && !reply.Message.IsSet), OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await Assert.That(ReplyIds(target)).IsEquivalentTo(["per_1"], CollectionOrdering.Matching);
        await Assert.That(Replies(_fake.Session)).IsEmpty();
    }

    [Test]
    public async Task ReconcileAsync_Should_Answer_The_Roots_Pending_Requests_In_Order()
    {
        var child = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var foreign = _fake.AddSession("ses_foreign", parentId: null);
        var first = Request("per_z") with
        {
            Save = ["save_z", "save_a"],
            Message = "Pending feedback",
            Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["audit"] = JsonSerializer.SerializeToElement(42) },
        };
        var second = Request("per_a");
        _fake.PendingPermissions(FakeOpenCode.SessionId, [first, second]);
        _fake.PendingPermissions("ses_child", [Request("per_child", "ses_child")]);
        _fake.PendingPermissions("ses_foreign", [Request("per_foreign", "ses_foreign")]);
        var received = new List<PermissionRequest>();
        var reply = Reply("feedback");
        var responder = _fake.Responder((request, _) =>
        {
            received.Add(request);
            return new(reply);
        });

        await responder.ReconcileAsync(CancellationToken.None);

        await Assert.That(received.Select(request => request.Id)).IsEquivalentTo(["per_z", "per_a"], CollectionOrdering.Matching);
        await Assert.That(received[0]).IsSameReferenceAs(first);
        await Assert.That(received[1]).IsSameReferenceAs(second);
        await Assert.That((received[0].SessionId, received[0].Action, received[0].Message)).IsEqualTo((FakeOpenCode.SessionId, "edit", "Pending feedback"));
        await Assert.That(received[0].Resources).IsEquivalentTo(["file.cs"], CollectionOrdering.Matching);
        await Assert.That(received[0].Save).IsEquivalentTo(["save_z", "save_a"], CollectionOrdering.Matching);
        await Assert.That(received[0].Metadata?["audit"].GetInt32()).IsEqualTo(42);
        await Assert.That(received[0].Source).IsSameReferenceAs(first.Source);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["per_z", "per_a"], CollectionOrdering.Matching);
        await _fake.Session.Received(1).ReplyToPermissionAsync("per_z", reply, OpenCodeRequestOptions.NoThrow, CancellationToken.None);
        await _fake.Session.Received(1).ReplyToPermissionAsync("per_a", reply, OpenCodeRequestOptions.NoThrow, CancellationToken.None);
        await child.DidNotReceive().ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await foreign.DidNotReceive().ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task ReconcileAsync_Should_Answer_An_Id_Only_Once_Across_The_Event_Stream()
    {
        _fake.PendingPermissions(FakeOpenCode.SessionId, [Request("per_shared"), Request("per_new")]);
        _fake.Session.ReplyToPermissionAsync("per_new", Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(ReplyError("not-found", "per_new"));
        var ids = new List<string>();
        var responder = _fake.Responder((request, _) =>
        {
            ids.Add(request.Id);
            return new(new SessionPermissionReplyRequest { Decision = PermissionReply.Reject });
        });
        await responder.RespondAsync(TurnEvents.PermissionAsked("per_shared"), CancellationToken.None);

        await responder.ReconcileAsync(CancellationToken.None);
        await responder.RespondAsync(TurnEvents.PermissionAsked("per_shared"), CancellationToken.None);

        await Assert.That(ids).IsEquivalentTo(["per_shared", "per_new"], CollectionOrdering.Matching);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["per_shared", "per_new"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReconcileAsync_Should_Surface_The_List_Failure_Without_Retrying()
    {
        var failure = new OpenCodeTransportException("snapshot failed");
        _fake.Session.ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionPermissionListResponse>(failure));
        var responder = _fake.Responder(onPermissionRequest: null);

        var error = await Assert.ThrowsAsync<OpenCodeTransportException>(async () => await responder.ReconcileAsync(CancellationToken.None));

        await Assert.That(error).IsSameReferenceAs(failure);
        await _fake.Session.Received(1).ListRequestsAsync(null, CancellationToken.None);
        await Assert.That(Replies(_fake.Session)).IsEmpty();
    }

    [Test]
    public async Task ReconcileAsync_Should_Apply_The_Selected_Not_Found_Policy()
    {
        _fake.PendingPermissions(FakeOpenCode.SessionId, [Request("per_missing"), Request("per_callback")]);
        foreach (var id in new[] { "per_missing", "per_callback" })
        {
            _fake.Session.ReplyToPermissionAsync(id, Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(ReplyError("not-found", id));
        }

        var failure = new InvalidOperationException("handler failed");
        var responder = _fake.Responder((request, _) =>
            request.Id == "per_callback" ? throw failure : new(Reply("absent")));

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await responder.ReconcileAsync(CancellationToken.None));

        await Assert.That(error).IsSameReferenceAs(failure);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["per_missing", "per_callback"], CollectionOrdering.Matching);
        var cleanup = Replies(_fake.Session)[1];
        var reply = (SessionPermissionReplyRequest)cleanup.GetArguments()[1]!; // The SDK requires a reply body.
        await Assert.That(reply.Decision).IsEqualTo(PermissionReply.Reject);
        await Assert.That(reply.Message.IsSet).IsFalse();
        await Assert.That(((CancellationToken)cleanup.GetArguments()[3]!).CanBeCanceled).IsTrue(); // The SDK's token parameter.
    }

    [Test]
    [Arguments("absent", "reject")]
    [Arguments("null", "reject")]
    [Arguments("empty", "reject")]
    [Arguments("space", "reject")]
    [Arguments("feedback", "reject")]
    [Arguments("absent", "always")]
    public async Task RespondAsync_Should_Settle_The_Child_Ask_Once_And_Preserve_Caller_Feedback(string message, string decision)
    {
        var child = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var reply = Reply(message) with
        {
            Decision = decision == "reject" ? PermissionReply.Reject : PermissionReply.Always,
            Message = message switch { "empty" => "", "space" => " ", _ => Reply(message).Message },
        };
        var responder = _fake.Responder((_, _) => new(reply));

        await responder.RespondAsync(Request("per_child", "ses_child"), CancellationToken.None);
        await responder.RespondAsync(Request("per_child", "ses_child"), CancellationToken.None);

        await Assert.That(Replies(child).Single().GetArguments()[1]).IsSameReferenceAs(reply);
    }

    [Test]
    public async Task ReconcileLocationAsync_Should_Answer_Only_Owned_Requests_In_Returned_Order()
    {
        using var cancellation = new CancellationTokenSource();
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var grandchild = _fake.AddSession("grandchild", "child");
        var foreign = _fake.AddSession("foreign", parentId: null);
        _fake.AddSession("negative", parentId: null);
        PermissionRequest[] requests = [Request("child_b-request", "child"), Request("foreign-request", "foreign"),
            Request("root_z-request"), Request("grandchild-request", "grandchild"), Request("root_a-request"), Request("negative-request", "negative")];
        LocationPermissions(requests);
        var received = new List<PermissionRequest>();
        var reply = Reply("feedback");
        var responder = _fake.Responder((request, token) =>
        {
            received.Add(request);
            return new(reply);
        });

        await responder.ReconcileLocationAsync(_fake.Permissions, Location, cancellation.Token);

        await Assert.That(received.Select(request => request.Id)).IsEquivalentTo(
            ["child_b-request", "root_z-request", "grandchild-request", "root_a-request"], CollectionOrdering.Matching);
        for (var index = 0; index < received.Count; index++)
        {
            var expected = requests[new[] { 0, 2, 3, 4 }[index]];
            await Assert.That(received[index]).IsSameReferenceAs(expected);
            await _fake.Sessions.GetSessionClient(expected.SessionId).Received(1)
                .ReplyToPermissionAsync(expected.Id, reply, OpenCodeRequestOptions.NoThrow, cancellation.Token);
        }
        await Assert.That(ReplyIds(child)).IsEquivalentTo(["child_b-request"], CollectionOrdering.Matching);
        await Assert.That(ReplyIds(grandchild)).IsEquivalentTo(["grandchild-request"], CollectionOrdering.Matching);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["root_z-request", "root_a-request"], CollectionOrdering.Matching);
        await Assert.That(Replies(foreign)).IsEmpty();
        await Assert.That(Replies(_fake.Sessions.GetSessionClient("negative"))).IsEmpty();
        await _fake.Permissions.Received(1).ListRequestsAsync(Arg.Is<PermissionRequestListRequest>(query => query.Location == Location), null, cancellation.Token);
        await child.DidNotReceive().ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await Assert.That(_fake.Sessions.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(SessionsClient.ListSessionsAsync))).IsEmpty();
    }

    [Test]
    public async Task ReconcileLocationAsync_Should_Attempt_An_Id_Once_Across_Snapshot_And_Live_Events()
    {
        var child = _fake.AddSession("child", FakeOpenCode.SessionId);
        var moved = _fake.AddSession("moved", FakeOpenCode.SessionId, directory: "other-location");
        LocationPermissions([Request("shared"), Request("fresh", "child")]);
        child.ReplyToPermissionAsync("fresh", Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(ReplyError("not-found", "fresh"));
        var ids = new List<string>();
        var reply = Reply("feedback");
        var responder = _fake.Responder((request, _) =>
        {
            ids.Add(request.Id);
            return new(reply);
        });

        await responder.ReconcileLocationAsync(_fake.Permissions, Location, CancellationToken.None);
        await responder.RespondAsync(TurnEvents.PermissionAsked("shared"), CancellationToken.None);
        await responder.RespondAsync(Request("fresh", "child"), CancellationToken.None);

        await Assert.That(ids).IsEquivalentTo(["shared", "fresh"], CollectionOrdering.Matching);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["shared"], CollectionOrdering.Matching);
        await Assert.That(ReplyIds(child)).IsEquivalentTo(["fresh"], CollectionOrdering.Matching);
        await _fake.Session.Received(1).ReplyToPermissionAsync("shared", reply, OpenCodeRequestOptions.NoThrow, CancellationToken.None);
        await child.Received(1).ReplyToPermissionAsync("fresh", reply, OpenCodeRequestOptions.NoThrow, CancellationToken.None);
        await moved.DidNotReceive().GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await moved.DidNotReceive().ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await _fake.Permissions.Received(1).ListRequestsAsync(Arg.Is<PermissionRequestListRequest>(query => query.Location == Location), null, CancellationToken.None);
    }

    [Test]
    [Arguments("list")]
    [Arguments("callback")]
    [Arguments("reply")]
    [Arguments("rejection")]
    [Arguments("joined-reply")]
    [Arguments("serial-callback")]
    public async Task ReconcileLocationAsync_Should_Surface_Failures_And_Join_Replies(string stage)
    {
        if (stage is "joined-reply" or "serial-callback")
        {
            await AssertLocationJoinAsync(stage);
            return;
        }
        using var cancellation = new CancellationTokenSource();
        var failure = new OpenCodeTransportException("location pass failed");
        var rejection = new OpenCodeTransportException("rejection failed");
        LocationPermissions([Request("first"), Request("second")]);
        if (stage == "list")
        {
            _fake.Permissions.ListRequestsAsync(Arg.Any<PermissionRequestListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromException<PermissionRequestListResponse>(failure));
        }
        if (stage is "reply" or "rejection") { FailReply(_fake.Session, "first", stage == "reply" ? failure : rejection); }
        var callbacks = new List<string>();
        var responder = _fake.Responder((request, _) =>
        {
            callbacks.Add(request.Id);
            return stage is "callback" or "rejection" ? throw failure : new(Reply("feedback"));
        });

        var error = await CaptureFailureAsync(() => responder.ReconcileLocationAsync(_fake.Permissions, Location, cancellation.Token).AsTask());

        if (stage == "rejection")
        {
            var aggregate = (await Assert.That(error).IsTypeOf<AggregateException>())!; // The assertion establishes the aggregate.
            await Assert.That(aggregate.InnerExceptions).IsEquivalentTo(new Exception[] { failure, rejection }, CollectionOrdering.Matching);
            await Assert.That(aggregate.InnerExceptions[0]).IsSameReferenceAs(failure);
            await Assert.That(aggregate.InnerExceptions[1]).IsSameReferenceAs(rejection);
        }
        else { await Assert.That(error).IsSameReferenceAs(failure); }
        string[] expected = stage == "list" ? [] : ["first"];
        await Assert.That(callbacks).IsEquivalentTo(expected, CollectionOrdering.Matching);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(expected, CollectionOrdering.Matching);
        if (expected.Length != 0)
        {
            await Assert.That(Equals(Replies(_fake.Session).Single().GetArguments()[3], cancellation.Token)).IsEqualTo(stage == "reply");
        }
    }

    private void LocationPermissions(IReadOnlyList<PermissionRequest> requests) =>
        _fake.Permissions.ListRequestsAsync(Arg.Any<PermissionRequestListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new PermissionRequestListResponse { Status = 200, Requests = requests, Location = new LocationPublicRef { Directory = "test-directory" } });

    private async Task AssertLocationJoinAsync(string stage)
    {
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releases = new List<TaskCompletionSource<bool>>();
        var callbacks = new List<string>();
        var reply = Reply("feedback");
        LocationPermissions([Request("first"), Request("second")]);
        if (stage == "joined-reply")
        {
            _fake.Session.ReplyToPermissionAsync("first", reply, OpenCodeRequestOptions.NoThrow, CancellationToken.None).Returns(async _ =>
            {
                await HoldFirstLocationOperationAsync(entered, releases);
                return new SessionPermissionReplyResponse { Status = 204 };
            });
        }
        var responder = _fake.Responder(async (request, _) =>
        {
            callbacks.Add(request.Id);
            if (stage == "serial-callback" && request.Id == "first") { await HoldFirstLocationOperationAsync(entered, releases); }
            return reply;
        });
        var outcome = CaptureFailureAsync(() => responder.ReconcileLocationAsync(_fake.Permissions, Location, CancellationToken.None).AsTask());
        try
        {
            await Assert.That(await Task.WhenAny(entered.Task, outcome)).IsSameReferenceAs(entered.Task);
            await Assert.That(callbacks).IsEquivalentTo(["first"], CollectionOrdering.Matching);
            await Assert.That(outcome.IsCompleted).IsFalse();
        }
        finally
        {
            foreach (var release in releases) { release.TrySetResult(true); }
            await outcome;
        }
        await Assert.That(await outcome).IsNull();
        await Assert.That(callbacks).IsEquivalentTo(["first", "second"], CollectionOrdering.Matching);
        await Assert.That(ReplyIds(_fake.Session)).IsEquivalentTo(["first", "second"], CollectionOrdering.Matching);
    }

    private static async Task HoldFirstLocationOperationAsync(TaskCompletionSource<bool> entered, List<TaskCompletionSource<bool>> releases)
    {
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        releases.Add(release);
        entered.TrySetResult(true);
        await release.Task;
    }

    private static PermissionRequest Request(string id = "per_1", string sessionId = FakeOpenCode.SessionId) => new()
    {
        Id = id,
        SessionId = sessionId,
        Action = "edit",
        Resources = ["file.cs"],
        Source = new PermissionSourceTool { Type = "tool", MessageId = "msg_edit", Id = "call_edit" },
    };

    private static SessionPermissionReplyRequest Reply(string message) => new()
    {
        Decision = PermissionReply.Once,
        Message = message switch { "absent" => default, "null" => Optional<string?>.Null, _ => "caller feedback" },
    };

    private static ICall[] Replies(SessionClient client) => [.. client.ReceivedCalls()
        .Where(call => call.GetMethodInfo().Name == nameof(SessionClient.ReplyToPermissionAsync))];

    private static IEnumerable<string> ReplyIds(SessionClient client) => Replies(client).Select(call => call.GetArguments()[0]).Cast<string>();

    private static void FailReply(SessionClient client, string requestId, Exception failure) =>
        client.ReplyToPermissionAsync(requestId, Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionPermissionReplyResponse>(failure));

    private static SessionPermissionReplyResponse ReplyError(string kind, string requestId)
    {
        const string unknownTag = "FuturePermissionError";
        IOpenCodeError? error = kind switch
        {
            "not-found" => new PermissionNotFoundError { RequestId = requestId, Message = "already settled" },
            "api" => new UnauthorizedError { Message = "reply denied" },
            "session-not-found" => new SessionNotFoundError { SessionId = "ses_missing", Message = "session missing" },
            "unknown-500" => new UnknownOpenCodeError(unknownTag, JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["_tag"] = unknownTag,
                ["message"] = "server failed",
            })),
            _ => null,
        };
        return new SessionPermissionReplyResponse
        {
            IsError = true,
            Status = kind switch { "api" => 401, "unknown-500" or "untyped-500" => 500, _ => 404 },
            Error = error,
            RawBody = error is null ? "reply denied" : JsonSerializer.Serialize(error, error.GetType()),
        };
    }

    private static async Task<Exception?> CaptureFailureAsync(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }
}
