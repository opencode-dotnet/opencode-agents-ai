using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using NSubstitute;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests;

public sealed class OpenCodeAgentTelemetryTests
{
    private const string Prompt = "hello";
    private const string Answer = "answer";
    private const string Caller = "caller";
    private const string FirstCaller = "first";
    private const string SecondCaller = "second";
    private const double StepACost = .01;
    private const double StepBCost = .02;
    private const double ExcludedCost = .05;
    private const double SuccessfulTurnCost = .03;
    private const long SuccessfulTurnInputs = 30;
    private const long SuccessfulTurnOutputs = 7;
    private const long ExpectedInputA = 10;
    private const long ExpectedInputB = 20;
    private const long ExpectedOutputA = 3;
    private const string StepA = "msg_a";
    private const string StepB = "msg_b";
    private const string ServerVersion = FakeOpenCode.DefaultServerVersion;
    private const string OtherVersion = "2.4.3";

    private static readonly ModelRef ModelA = new() { Id = "model_a", ProviderId = "provider_a" };
    private static readonly ModelRef ModelB = new() { Id = "model_b", ProviderId = "provider_b" };
    private static readonly TokenUsageInfo TokensA = new() { Input = 10, Output = 3, Reasoning = 1, Cache = new TokenUsageInfoCache { Read = 2, Write = 0 } };
    private static readonly TokenUsageInfo TokensB = new() { Input = 20, Output = 4, Reasoning = 2, Cache = new TokenUsageInfoCache { Read = 5, Write = 0 } };

    private readonly FakeOpenCode _fake = new();

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_Tag_The_Current_Activity_With_The_Session_Id(bool attached)
    {
        const string attachedId = "ses_attached";
        var sessionId = attached ? attachedId : FakeOpenCode.SessionId;
        if (attached) { _fake.AddSession(attachedId, parentId: null); }
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start(Caller);
        KeyValuePair<string, object?>[] callerTags = [new("app.request", "test"), new("gen_ai.provider.name", "opencode")];
        foreach (var tag in callerTags) { activity.SetTag(tag.Key, tag.Value); }
        KeyValuePair<string, object?>[] atAdmission = [];
        _fake.OnPrompt(request =>
        {
            atAdmission = [.. activity.TagObjects];
            return SuccessfulTurn(request, sessionId);
        }, admittedAt: 1, sessionId: sessionId);
        await using var agent = new OpenCodeAgent(_fake.Client);
        var session = attached ? await agent.CreateSessionAsync(attachedId) : await agent.CreateSessionAsync();

        var response = await agent.RunAsync(Prompt, session);

        await Assert.That(atAdmission).IsEquivalentTo([.. callerTags, .. ExpectedTags(sessionId: sessionId)], CollectionOrdering.Matching);
        await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(
            [.. callerTags, .. ExpectedTags(model: ModelB, cost: SuccessfulTurnCost, sessionId: sessionId)], CollectionOrdering.Matching);
        await Assert.That(response.Text).IsEqualTo(Answer);
        await Assert.That(response.Usage?.InputTokenCount).IsEqualTo(SuccessfulTurnInputs);
        await Assert.That(response.Usage?.OutputTokenCount).IsEqualTo(SuccessfulTurnOutputs);
        await Assert.That(activity.OperationName).IsEqualTo(Caller);
        await Assert.That(activity.Status).IsEqualTo(ActivityStatusCode.Unset);
        await Assert.That(activity.Duration).IsEqualTo(TimeSpan.Zero);
    }

    [Test]
    public async Task RunStreamingAsync_Should_Keep_The_Captured_Activity_Between_Pulls()
    {
        var startA = TurnEvents.StepStarted(ModelA, StepA);
        var endA = TurnEvents.StepEnded(TokensA, StepACost, StepA);
        var startB = TurnEvents.StepStarted(ModelB, StepB);
        var endB = TurnEvents.StepEnded(TokensB, StepBCost, StepB);
        var text = TurnEvents.Text(Answer, assistantMessageId: StepA);
        var terminal = TurnEvents.Succeeded();
        IEvent? delivery = null;
        _fake.OnPrompt(request =>
        {
            delivery = Delivery(request);
            return FinishBus([delivery, startA, text, endA, startB, endB, terminal]);
        });
        using var telemetry = new TelemetryCapture();
        using var caller = telemetry.Start(Caller);
        await using var agent = new OpenCodeAgent(_fake.Client);
        await using var run = agent.RunStreamingAsync(Prompt).GetAsyncEnumerator();
        var contents = new List<AIContent>();
        while (await run.MoveNextAsync())
        {
            contents.AddRange(run.Current.Contents);
            if (run.Current.Text == Answer) { break; }
        }

        await Assert.That(contents.OfType<TextContent>().Select(item => item.Text)).IsEquivalentTo([Answer], CollectionOrdering.Matching);
        using var child = telemetry.Start("consumer");
        while (await run.MoveNextAsync()) { contents.AddRange(run.Current.Contents); }

        await Assert.That(child.TagObjects.ToArray()).IsEmpty();
        await Assert.That(caller.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(model: ModelB, cost: SuccessfulTurnCost), CollectionOrdering.Matching);
        object?[] expectedRaw = [delivery, startA, text, endA, startB, endB, terminal];
        long?[] expectedInputs = [ExpectedInputA, ExpectedInputB];
        await Assert.That(contents.Select(item => item.RawRepresentation)).IsEquivalentTo(expectedRaw, CollectionOrdering.Matching);
        await Assert.That(contents.OfType<UsageContent>().Select(item => item.Details.InputTokenCount)).IsEquivalentTo(expectedInputs, CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunStreamingAsync_Should_Capture_At_First_Pull_Not_Enumerable_Creation()
    {
        _fake.OnPrompt(SuccessfulTurn);
        using var telemetry = new TelemetryCapture();
        using var creation = telemetry.Start("creation");
        await using var agent = new OpenCodeAgent(_fake.Client);
        var deferred = agent.RunStreamingAsync(Prompt);

        using var enumeration = telemetry.Start("enumeration");
        var contents = await ReadContentsAsync(deferred);

        await Assert.That(creation.TagObjects.ToArray()).IsEmpty();
        await Assert.That(enumeration.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(model: ModelB, cost: SuccessfulTurnCost), CollectionOrdering.Matching);
        await Assert.That(contents.OfType<TextContent>().Select(item => item.Text)).IsEquivalentTo([Answer], CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunAsync_Should_Not_Query_The_Server_Without_An_Activity()
    {
        _fake.OnPrompt(SuccessfulTurn);
        await using var agent = new OpenCodeAgent(_fake.Client);
        var original = Activity.Current;
        try
        {
            Activity.Current = null;
            await Assert.That(Activity.Current).IsNull();

            var response = await agent.RunAsync(Prompt);

            await Assert.That(response.Text).IsEqualTo(Answer);
            await Assert.That(_fake.Server.ReceivedCalls()).IsEmpty();
        }
        finally
        {
            Activity.Current = original;
        }

        _fake.Emit(TurnEvents.Connected());
        using var telemetry = new TelemetryCapture();
        using var eligible = telemetry.Start("eligible");
        await agent.RunAsync(Prompt);

        await _fake.Server.Received(1).GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await Assert.That(eligible.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(model: ModelB, cost: SuccessfulTurnCost), CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("success")]
    [Arguments("api")]
    [Arguments("transport")]
    [Arguments("local")]
    public async Task RunAsync_Should_Fetch_The_Server_Version_Once_Per_Agent(string outcome)
    {
        var failure = outcome switch
        {
            "api" => new OpenCodeApiException("denied", 403, error: null, rawBody: null),
            "transport" => new OpenCodeTransportException("offline"),
            "local" => new InvalidOperationException("local lookup failed"),
            _ => (Exception?)null,
        };
        if (failure is not null)
        {
            _fake.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(_ => Task.FromException<ServerInfoResponse>(failure));
        }
        _fake.OnPrompt(SuccessfulTurn);
        using var telemetry = new TelemetryCapture();
        await using var agent = new OpenCodeAgent(_fake.Client);

        using var first = telemetry.Start(FirstCaller);
        var one = await agent.RunAsync(Prompt);
        _fake.Emit(TurnEvents.Connected());
        using var second = telemetry.Start(SecondCaller);
        var two = await agent.RunAsync(Prompt);

        await _fake.Server.Received(1).GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        var expected = ExpectedTags(failure is null ? ServerVersion : null, ModelB, SuccessfulTurnCost);
        foreach (var activity in new[] { first, second })
        {
            await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(expected, CollectionOrdering.Matching);
        }
        string[] texts = [one.Text, two.Text];
        long?[] inputs = [one.Usage?.InputTokenCount, two.Usage?.InputTokenCount];
        long?[] outputs = [one.Usage?.OutputTokenCount, two.Usage?.OutputTokenCount];
        long?[] expectedInputs = [SuccessfulTurnInputs, SuccessfulTurnInputs];
        long?[] expectedOutputs = [SuccessfulTurnOutputs, SuccessfulTurnOutputs];
        await Assert.That(texts).IsEquivalentTo([Answer, Answer], CollectionOrdering.Matching);
        await Assert.That(inputs).IsEquivalentTo(expectedInputs, CollectionOrdering.Matching);
        await Assert.That(outputs).IsEquivalentTo(expectedOutputs, CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunAsync_Should_Not_Consume_The_Server_Lookup_Without_Text()
    {
        _fake.OnPrompt(SuccessfulTurn);
        using var telemetry = new TelemetryCapture();
        await using var agent = new OpenCodeAgent(_fake.Client);
        ChatMessage[][] emptyInputs = [[], [new ChatMessage(ChatRole.User, "")]];
        foreach (var messages in emptyInputs)
        {
            using var activity = telemetry.Start("empty");

            var response = await agent.RunAsync(messages);

            await Assert.That(_fake.Session.ReceivedCalls()).IsEmpty();
            await Assert.That(_fake.Sessions.ReceivedCalls()).IsEmpty();
            await Assert.That(_fake.Server.ReceivedCalls()).IsEmpty();
            await Assert.That(response.Messages).IsEmpty();
            await Assert.That(activity.TagObjects.ToArray()).IsEmpty();
        }

        using var nonempty = telemetry.Start("nonempty");
        var final = await agent.RunAsync(Prompt);

        await _fake.Server.Received(1).GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await Assert.That(final.Text).IsEqualTo(Answer);
        await Assert.That(nonempty.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(model: ModelB, cost: SuccessfulTurnCost), CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_Share_The_Only_InFlight_Server_Lookup(bool reenter)
    {
        var release = new TaskCompletionSource<ServerInfoResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var firstToken = new CancellationTokenSource();
        using var secondToken = new CancellationTokenSource();
        using var telemetry = new TelemetryCapture();
        await using var agent = new OpenCodeAgent(_fake.Client);
        var firstSession = await agent.CreateSessionAsync(FakeOpenCode.SessionId);
        var secondSession = await agent.CreateSessionAsync(FakeOpenCode.SessionId);
        using var second = telemetry.Start(SecondCaller);
        using var first = telemetry.Start(FirstCaller);
        var two = Task.FromResult<Exception?>(null);
        var startDuringLookup = reenter;
        _fake.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(release.Task).AndDoes(_ =>
            {
                if (!startDuringLookup) { return; }
                startDuringLookup = false;
                StartSecond();
            });
        var one = CaptureFailureAsync(() => agent.RunAsync(Prompt, firstSession, cancellationToken: firstToken.Token));
        if (!reenter) { StartSecond(); }
        using var checks = Assert.Multiple();
        Exception?[] errors;
        try
        {
            await Assert.That(one.IsCompleted).IsFalse();
            await Assert.That(two.IsCompleted).IsFalse();
            await Assert.That(first.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null), CollectionOrdering.Matching);
            await Assert.That(second.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null), CollectionOrdering.Matching);
            await Assert.That(_fake.Session.ReceivedCalls()).IsEmpty();
            await Assert.That(LookupTokens()).IsEquivalentTo([firstToken.Token], CollectionOrdering.Matching);
            await Assert.That(_fake.Client.Events.ReceivedCalls()).IsEmpty();
        }
        finally
        {
            _fake.EndBus();
            await firstToken.CancelOnWorkerAsync();
            await secondToken.CancelOnWorkerAsync();
            release.SetResult(FakeOpenCode.ServerInfo(ServerVersion));
            errors = await Task.WhenAll(one, two);
        }

        var firstError = await Assert.That(errors[0]).IsTypeOf<OperationCanceledException>();
        var secondError = await Assert.That(errors[1]).IsTypeOf<OperationCanceledException>();
        await Assert.That(firstError?.CancellationToken).IsEqualTo(firstToken.Token);
        await Assert.That(secondError?.CancellationToken).IsEqualTo(secondToken.Token);
        await Assert.That(_fake.Client.Events.ReceivedCalls()).IsEmpty();
        await Assert.That(_fake.Session.ReceivedCalls()).IsEmpty();

        void StartSecond()
        {
            var prior = Activity.Current;
            Activity.Current = second;
            try { two = CaptureFailureAsync(() => agent.RunAsync(Prompt, secondSession, cancellationToken: secondToken.Token)); }
            finally { Activity.Current = prior; }
        }
    }

    [Test]
    public async Task RunAsync_Should_Tag_The_Waiting_Caller_When_The_Lookup_Succeeds_After_Owner_Cancellation()
    {
        const string ownerId = "ses_owner";
        var ownerClient = _fake.AddSession(ownerId, parentId: null);
        var lookup = new TaskCompletionSource<ServerInfoResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fake.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(lookup.Task);
        _fake.OnPrompt(request => FinishBus(SuccessfulTurn(request)));
        using var cancellation = new CancellationTokenSource();
        using var telemetry = new TelemetryCapture();
        await using var agent = new OpenCodeAgent(_fake.Client);
        var ownerSession = await agent.CreateSessionAsync(ownerId);
        var waitingSession = await agent.CreateSessionAsync(FakeOpenCode.SessionId);

        using var ownerActivity = telemetry.Start(FirstCaller);
        var owner = CaptureFailureAsync(() => agent.RunAsync(Prompt, ownerSession, cancellationToken: cancellation.Token));
        using var waitingActivity = telemetry.Start(SecondCaller);
        var waiting = agent.RunAsync(Prompt, waitingSession);
        try
        {
            await Assert.That(owner.IsCompleted).IsFalse();
            await Assert.That(waiting.IsCompleted).IsFalse();
            await Assert.That(ownerActivity.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null, sessionId: ownerId), CollectionOrdering.Matching);
            await Assert.That(waitingActivity.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null), CollectionOrdering.Matching);
            await Assert.That(LookupTokens()).IsEquivalentTo([cancellation.Token], CollectionOrdering.Matching);
            await Assert.That(_fake.Client.Events.ReceivedCalls()).IsEmpty();
            await Assert.That(ownerClient.ReceivedCalls()).IsEmpty();
            await Assert.That(_fake.Session.ReceivedCalls()).IsEmpty();
        }
        finally
        {
            await cancellation.CancelOnWorkerAsync();
            lookup.SetResult(FakeOpenCode.ServerInfo(OtherVersion));
            await Task.WhenAll(owner, waiting);
        }

        var error = await Assert.That(await owner).IsTypeOf<OperationCanceledException>();
        await Assert.That(error?.CancellationToken).IsEqualTo(cancellation.Token);
        await Assert.That(ownerClient.ReceivedCalls()).IsEmpty();
        await Assert.That(ownerActivity.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null, sessionId: ownerId), CollectionOrdering.Matching);
        await Assert.That((await waiting).Text).IsEqualTo(Answer);
        await Assert.That(LookupTokens()).IsEquivalentTo([cancellation.Token], CollectionOrdering.Matching);
        await Assert.That(waitingActivity.TagObjects.ToArray()).IsEquivalentTo(
            ExpectedTags(OtherVersion, ModelB, SuccessfulTurnCost), CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunAsync_Should_Preserve_Caller_Cancellation_During_Server_Lookup()
    {
        using var cancellation = new CancellationTokenSource();
        var lookup = new TaskCompletionSource<ServerInfoResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
        _fake.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(lookup.Task);
        _fake.OnPrompt(SuccessfulTurn);
        using var telemetry = new TelemetryCapture();
        await using var agent = new OpenCodeAgent(_fake.Client);
        using var cancelled = telemetry.Start("cancelled");

        var run = CaptureFailureAsync(() => agent.RunAsync(Prompt, cancellationToken: cancellation.Token));
        Exception? failure;
        try
        {
            await Assert.That(LookupTokens()).IsEquivalentTo([cancellation.Token], CollectionOrdering.Matching);
            await Assert.That(run.IsCompleted).IsFalse();
            await Assert.That(_fake.Client.Events.ReceivedCalls()).IsEmpty();
            await Assert.That(_fake.Session.ReceivedCalls()).IsEmpty();
        }
        finally
        {
            await cancellation.CancelOnWorkerAsync();
            lookup.TrySetCanceled(cancellation.Token);
            failure = await run;
        }

        await Assert.That(LookupTokens()).IsEquivalentTo([cancellation.Token], CollectionOrdering.Matching);
        var error = await Assert.That(failure).IsTypeOf<OperationCanceledException>();
        await Assert.That(error?.CancellationToken).IsEqualTo(cancellation.Token);
        await Assert.That(_fake.Client.Events.ReceivedCalls()).IsEmpty();
        await Assert.That(_fake.Session.ReceivedCalls()).IsEmpty();
        await Assert.That(cancelled.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null), CollectionOrdering.Matching);

        using var later = telemetry.Start("later");
        var response = await agent.RunAsync(Prompt);

        await Assert.That(response.Text).IsEqualTo(Answer);
        await Assert.That(LookupTokens()).IsEquivalentTo([cancellation.Token], CollectionOrdering.Matching);
        await Assert.That(later.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version: null, model: ModelB, cost: SuccessfulTurnCost), CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunAsync_Should_Only_Tag_Steps_Of_The_Response()
    {
        const string childId = "ses_child";
        const string foreignId = "ses_foreign";
        const string checkpoint = "settled";
        var child = _fake.AddSession(childId, FakeOpenCode.SessionId);
        var active = new Dictionary<string, SessionActive>(StringComparer.Ordinal)
        {
            [FakeOpenCode.SessionId] = new SessionActive { Type = "running" },
        };
        var settled = false;
        _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => new SessionActiveResponse
            {
                Status = 200,
                Active = settled ? new Dictionary<string, SessionActive>(StringComparer.Ordinal) : active,
            });
        var preDelivery = IgnoredStep("queued", FakeOpenCode.SessionId);
        IEvent[] otherSessions = [.. IgnoredStep("child", childId), .. IgnoredStep("foreign", foreignId)];
        IEvent[] wake = [TurnEvents.Delivered("notice"), TurnEvents.StepStarted(ModelA, "wake"), TurnEvents.StepEnded(TokensB, StepACost, "wake"), TurnEvents.Succeeded()];
        IEvent[] settling = [.. IgnoredStep("another_turn", FakeOpenCode.SessionId), .. IgnoredStep("child_wake", childId),
            TurnEvents.PermissionAsked(checkpoint, childId), TurnEvents.Enqueued("notice"), .. wake];
        var original = new List<IEvent>();
        _fake.OnPrompt(request =>
        {
            original.AddRange(SuccessfulTurn(request));
            return FinishBus([.. preDelivery, .. original.Take(original.Count - 1), .. otherSessions, original[^1], .. settling]);
        });
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start(Caller);
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions
        {
            OnPermissionRequest = (_, _) =>
            {
                settled = true;
                return new(new SessionPermissionReplyRequest { Decision = PermissionReply.Once });
            },
        });
        await using var run = agent.RunStreamingAsync(Prompt).GetAsyncEnumerator();

        await Assert.That(await run.MoveNextAsync()).IsTrue();
        await Assert.That(run.Current.Contents.Single().RawRepresentation).IsSameReferenceAs(original[0]);
        var atDelivery = activity.TagObjects.ToArray();
        var contents = new List<AIContent>(run.Current.Contents);
        while (await run.MoveNextAsync()) { contents.AddRange(run.Current.Contents); }

        await Assert.That(atDelivery).IsEquivalentTo(ExpectedTags(), CollectionOrdering.Matching);
        await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(model: ModelA, cost: SuccessfulTurnCost + StepACost), CollectionOrdering.Matching);
        IEnumerable<object?> expectedRaw = original.Concat(wake);
        (long?, long?)[] expectedUsage = [(ExpectedInputA, ExpectedOutputA), (ExpectedInputB, 4), (ExpectedInputB, 4)];
        await Assert.That(contents.Select(item => item.RawRepresentation)).IsEquivalentTo(expectedRaw, CollectionOrdering.Matching);
        await Assert.That(contents.OfType<UsageContent>().Select(item => (item.Details.InputTokenCount, item.Details.OutputTokenCount)))
            .IsEquivalentTo(expectedUsage, CollectionOrdering.Matching);
        await child.Received(1).ReplyToPermissionAsync(checkpoint, Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments("a", .01)]
    [Arguments("b", .02)]
    [Arguments("c", null)]
    [Arguments("d", null)]
    [Arguments("e", null)]
    [Arguments("f", .02)]
    [Arguments("g", .02)]
    public async Task RunAsync_Should_Count_Each_Step_Cost_Once_Across_A_Reconnect(string row, double? expectedCost)
    {
        const string failedMessage = "step failed";
        var stepError = new SessionStructuredError { Type = "model_error", Message = failedMessage };
        var storedText = new SessionMessageAssistantText { Text = Answer };
        var assistant = TurnEvents.StoredAssistant(row == "d" ? "msg_failed_stored" : StepA, row == "d" ? [] : [storedText], TokensA,
            row == "d" ? SessionMessageAssistantFinish.Error : SessionMessageAssistantFinish.Stop) with
        {
            Cost = row == "d" ? ExcludedCost : expectedCost,
            Error = row == "d" ? stepError : null,
        };
        var start = TurnEvents.StepStarted(ModelA, StepA);
        var end = TurnEvents.StepEnded(TokensA, row == "a" ? StepACost : StepBCost, StepA);
        var failed = TurnEvents.StepFailed(TokensA, ExcludedCost, "msg_failed_live", stepError);
        var terminal = row == "e" ? TurnEvents.Failed(failedMessage) : TurnEvents.Succeeded();
        var marker = TurnEvents.Connected("event_reconnect");
        var idle = TurnEvents.StoredIdle("idle_original", SessionMessageIdleOutcome.Succeeded);
        IEvent? delivery = null;
        _fake.OnPrompt(request =>
        {
            delivery = Delivery(request);
            if (row != "e") { ArrangeSnapshots(row, TurnEvents.StoredUser(PromptId(request)), assistant, idle); }
            return FinishBus(row switch
            {
                "a" => [delivery, start, end, marker, terminal],
                "e" => [delivery, failed, terminal],
                "g" => [delivery, marker, end, terminal],
                _ => [delivery, marker, terminal],
            });
        });
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start(Caller);
        await using var agent = new OpenCodeAgent(_fake.Client);
        var contents = new List<AIContent>();

        var error = await CaptureFailureAsync(async () =>
        {
            await foreach (var update in agent.RunStreamingAsync(Prompt)) { contents.AddRange(update.Contents); }
        });

        await Assert.That(error?.GetType()).IsEqualTo(row == "e" ? typeof(InvalidOperationException) : null);
        await Assert.That(error?.Message).IsEqualTo(row == "e" ? "Session error: " + failedMessage : null);
        object?[] orderedRaw = row switch
        {
            "a" => [delivery, start, end, marker, storedText],
            "d" => [delivery, marker],
            "f" => [delivery, marker, terminal, storedText, assistant],
            "e" => [delivery, failed, terminal],
            "g" => [delivery, marker, storedText, assistant, end, terminal],
            _ => [delivery, marker, storedText, assistant],
        };
        await Assert.That(contents.Select(item => item.RawRepresentation)).IsEquivalentTo(orderedRaw, CollectionOrdering.Matching);
        string[] expectedText = row is "d" or "e" ? [] : [Answer];
        await Assert.That(contents.OfType<TextContent>().Select(item => item.Text)).IsEquivalentTo(expectedText, CollectionOrdering.Matching);
        object?[] expectedSource = row switch
        {
            "a" => [end],
            "d" or "e" => [],
            _ => [assistant],
        };
        (long?, long?, long?, long?)[] expectedUsage = row is "d" or "e" ? [] : [(ExpectedInputA, ExpectedOutputA, 1, 2)];
        UsageContent[] usage = [.. contents.OfType<UsageContent>()];
        await Assert.That(usage.Select(item => item.RawRepresentation)).IsEquivalentTo(expectedSource, CollectionOrdering.Matching);
        await Assert.That(usage.Select(item => (item.Details.InputTokenCount, item.Details.OutputTokenCount, item.Details.ReasoningTokenCount, item.Details.CachedInputTokenCount)))
            .IsEquivalentTo(expectedUsage, CollectionOrdering.Matching);
        if (row == "g") { await Assert.That(contents[^2].GetType()).IsEqualTo(typeof(AIContent)); }
        await _fake.Session.Received(row == "e" ? 0 : 2)
            .ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await Assert.That(activity.TagObjects.ToArray())
            .IsEquivalentTo(ExpectedTags(model: row == "a" ? ModelA : null, cost: expectedCost), CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunAsync_Should_Reset_Cost_For_The_Next_Run()
    {
        using var telemetry = new TelemetryCapture();
        await using var agent = new OpenCodeAgent(_fake.Client);
        foreach (var cost in new[] { StepACost, StepBCost })
        {
            _fake.OnPrompt(request => [Delivery(request), TurnEvents.StepEnded(TokensA, cost, StepA), TurnEvents.Succeeded()]);
            using var activity = telemetry.Start("cost");

            await agent.RunAsync(Prompt);

            await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(cost: cost), CollectionOrdering.Matching);
            _fake.Emit(TurnEvents.Connected());
        }
        await _fake.Server.Received(1).GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RunAsync_Should_Not_Share_Server_Version_Between_Agents()
    {
        _fake.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(FakeOpenCode.ServerInfo(ServerVersion), FakeOpenCode.ServerInfo(OtherVersion));
        using var telemetry = new TelemetryCapture();
        foreach (var version in new[] { ServerVersion, OtherVersion })
        {
            using var activity = telemetry.Start("agent");
            await using var agent = new OpenCodeAgent(_fake.Client);

            await agent.RunAsync(Prompt);

            await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(ExpectedTags(version), CollectionOrdering.Matching);
            _fake.Emit(TurnEvents.Connected());
        }
        await _fake.Server.Received(2).GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    private static IEvent Delivery(SessionPromptRequest request, string sessionId = FakeOpenCode.SessionId) =>
        TurnEvents.Delivered(PromptId(request), sessionId);

    private static string PromptId(SessionPromptRequest request) =>
        request.Id.Value ?? throw new InvalidOperationException("The telemetry fixture needs the admitted prompt id.");

    private static IEvent[] SuccessfulTurn(SessionPromptRequest request) => SuccessfulTurn(request, FakeOpenCode.SessionId);

    private static IEvent[] SuccessfulTurn(SessionPromptRequest request, string sessionId) =>
    [
        Delivery(request, sessionId),
        TurnEvents.StepStarted(ModelA, StepA, sessionId),
        TurnEvents.Text(Answer, sessionId, StepA),
        TurnEvents.StepEnded(TokensA, StepACost, StepA, sessionId),
        TurnEvents.StepStarted(ModelB, StepB, sessionId),
        TurnEvents.StepEnded(TokensB, StepBCost, StepB, sessionId),
        TurnEvents.Succeeded(sessionId),
    ];

    private static IEvent[] IgnoredStep(string id, string sessionId) =>
    [
        TurnEvents.StepStarted(new ModelRef { Id = id, ProviderId = "ignored_provider" }, id, sessionId),
        TurnEvents.StepEnded(TokensB, ExcludedCost, id, sessionId),
    ];

    private static List<KeyValuePair<string, object?>> ExpectedTags(string? version = ServerVersion,
        ModelRef? model = null, double? cost = null, string sessionId = FakeOpenCode.SessionId)
    {
        var tags = new List<KeyValuePair<string, object?>> { new("gen_ai.conversation.id", sessionId) };
        if (version is not null) { tags.Add(new("opencode.server.version", version)); }
        if (model is not null)
        {
            tags.Add(new("gen_ai.response.model", model.Id));
            tags.Add(new("opencode.model.provider_id", model.ProviderId));
        }
        if (cost is not null) { tags.Add(new("opencode.cost", cost.Value)); }
        return tags;
    }

    private IEnumerable<IEvent> FinishBus(IEnumerable<IEvent> events)
    {
        foreach (var item in events) { yield return item; }
        _fake.EndBus();
    }

    private void ArrangeSnapshots(string row, SessionMessageUser user, SessionMessageAssistant assistant, SessionMessageIdle idle)
    {
        var final = Snapshot(row == "g" ? [assistant, user] : [idle, assistant, user]);
        var initial = row == "f" ? Snapshot([assistant with { Content = [], Tokens = null, Finish = null, Cost = null }, user]) : final;
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(initial, final);
    }

    private static SessionMessageListResponse Snapshot(IReadOnlyList<ISessionMessageInfo> messages) =>
        new() { Status = 200, Messages = messages, Cursor = new ListCursor() };

    private CancellationToken[] LookupTokens() =>
        [.. _fake.Server.ReceivedCalls().Select(call => call.GetArguments().OfType<CancellationToken>().Single())];

    private static async Task<List<AIContent>> ReadContentsAsync(IAsyncEnumerable<AgentResponseUpdate> updates)
    {
        var contents = new List<AIContent>();
        await foreach (var update in updates.WithCancellation(CancellationToken.None)) { contents.AddRange(update.Contents); }
        return contents;
    }

    private static async Task<Exception?> CaptureFailureAsync(Func<Task> run)
    {
        try
        {
            await run();
            return null;
        }
        catch (Exception error)
        {
            return error;
        }
    }
}
