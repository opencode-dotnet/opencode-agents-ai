using System.Diagnostics;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using NSubstitute;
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
    private const double StepACost = .01;
    private const double StepBCost = .02;
    private const double ExcludedCost = .05;
    private const double SuccessfulTurnCost = .03;
    private const long SuccessfulTurnInputs = 37;
    private const long SuccessfulTurnOutputs = 10;
    private const long ExpectedInputA = 12;
    private const long ExpectedInputB = 25;
    private const long ExpectedOutputA = 4;
    private const string StepA = "msg_a";
    private const string StepB = "msg_b";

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
        await Assert.That(response.Messages.Select(message => message.AdditionalProperties?["Cost"]).OfType<double>().ToArray())
            .IsEquivalentTo([StepACost, StepBCost], CollectionOrdering.Matching);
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
        (long?, long?)[] expectedUsage = [(ExpectedInputA, ExpectedOutputA), (ExpectedInputB, 6), (ExpectedInputB, 6)];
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

    private static List<KeyValuePair<string, object?>> ExpectedTags(
        ModelRef? model = null, double? cost = null, string sessionId = FakeOpenCode.SessionId)
    {
        var tags = new List<KeyValuePair<string, object?>> { new("gen_ai.conversation.id", sessionId) };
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
        var final = Snapshot([idle, assistant, user]);
        var initial = row switch
        {
            "f" => Snapshot([assistant with { Content = [], Tokens = null, Finish = null, Cost = null }, user]),
            "g" => Snapshot([assistant, user]),
            _ => final,
        };
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(initial, final);
    }

    private static SessionMessageListResponse Snapshot(IReadOnlyList<ISessionMessageInfo> messages) =>
        new() { Status = 200, Messages = messages, Cursor = new ListCursor() };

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
