using System.Text.Json;
using Microsoft.Extensions.AI;
using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Turns;

public sealed class TurnRefreshTests
{
    private static readonly RunPrompt Prompt = new(FakeOpenCode.SessionId, "msg_prompt", 1);

    private readonly FakeOpenCode _fake = new();
    private readonly TurnEventMapper _mapper = new("agent_test", "msg_prompt");

    [Test]
    public async Task RefreshAsync_Should_Not_Read_The_Stored_Turn_When_The_Permission_List_Fails()
    {
        var failure = new OpenCodeTransportException("location failed");
        _fake.Permissions.ListRequestsAsync(Arg.Any<PermissionRequestListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<PermissionRequestListResponse>(failure));

        var error = await Assert.ThrowsAsync<OpenCodeTransportException>(async () => await Refresh().RefreshAsync(CancellationToken.None));

        await Assert.That(error).IsSameReferenceAs(failure);
        await Assert.That(_fake.Session.ReceivedCalls().Where(call => call.GetMethodInfo().Name == nameof(SessionClient.ListMessagesAsync))).IsEmpty();
    }

    [Test]
    public async Task ReadAsync_Should_Find_The_Prompt_Across_Ordered_Pages()
    {
        using var cancellation = new CancellationTokenSource();
        var first = TurnEvents.StoredAssistant("a1", [new SessionMessageAssistantText { Text = "one" }]);
        var second = TurnEvents.StoredAssistant("a2", [new SessionMessageAssistantText { Text = "two" }]);
        var idle = TurnEvents.StoredIdle("idle1", SessionMessageIdleOutcome.Failed);
        var queries = new List<SessionMessageListRequest>();
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), null, cancellation.Token).Returns(call =>
        {
            var query = call.Arg<SessionMessageListRequest>();
            queries.Add(query);
            return query.Cursor switch
            {
                null => Page([TurnEvents.StoredIdle("idle2", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredAssistant("later", [new SessionMessageAssistantText { Text = "foreign" }]), TurnEvents.StoredUser("later-user")], "opaque-a"),
                "opaque-a" => Page([idle, second], "opaque-b"),
                _ => Page([first, TurnEvents.StoredUser("msg_prompt"), TurnEvents.StoredIdle("older", SessionMessageIdleOutcome.Failed)]),
            };
        });

        var result = await Refresh().ReadAsync(cancellation.Token);

        await Assert.That(result.Delivered).IsTrue();
        await Assert.That(result.Open).IsFalse();
        await Assert.That(result.Ended).IsEqualTo(1);
        await Assert.That(result.OriginalFailed).IsTrue();
        await Assert.That(Texts(result)).IsEquivalentTo(["one", "two"], CollectionOrdering.Matching);
        string?[] messageIds = ["a1", "a2"];
        await Assert.That(result.Updates.Select(update => update.MessageId)).IsEquivalentTo(messageIds, CollectionOrdering.Matching);
        await Assert.That(result.Failure?.Message).IsEqualTo("Session error: the turn failed while the event stream was reconnecting");
        await Assert.That(queries.Count).IsEqualTo(3);
        await Assert.That(queries.Select(query => query.Cursor)).IsEquivalentTo([null, "opaque-a", "opaque-b"], CollectionOrdering.Matching);
        ListOrder?[] orders = [ListOrder.Descending, null, null];
        await Assert.That(queries.Select(query => query.Order)).IsEquivalentTo(orders, CollectionOrdering.Matching);
        foreach (var query in queries)
        {
            await Assert.That(query.Limit).IsEqualTo(200);
            await Assert.That(query.Type).IsNull();
        }
        await Assert.That(_fake.Permissions.ReceivedCalls()).IsEmpty();
    }

    [Test]
    public async Task ReadAsync_Should_Stop_At_The_Failed_Turn_Of_The_Prompt()
    {
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Page(
        [
            TurnEvents.StoredAssistant("a2", [new SessionMessageAssistantText { Text = "answer to the notice" }]), TurnEvents.StoredNotice("notice"),
            TurnEvents.StoredIdle("idle", SessionMessageIdleOutcome.Failed), TurnEvents.StoredAssistant("a1", [new SessionMessageAssistantText { Text = "one" }]), TurnEvents.StoredUser("msg_prompt"),
        ]));

        var result = await Refresh().ReadAsync(CancellationToken.None);

        await Assert.That(result.OriginalFailed).IsTrue();
        await Assert.That(result.Open).IsFalse();
        await Assert.That(Texts(result)).IsEquivalentTo(["one"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ReadAsync_Should_Not_Start_Recovery_When_The_Prompt_Is_Not_Stored()
    {
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Page([]));

        var result = await Refresh().ReadAsync(CancellationToken.None);

        await Assert.That(result.Delivered).IsFalse();
        await Assert.That(result.Open).IsFalse();
        await Assert.That(result.Updates).IsEmpty();
        await Assert.That(_mapper.Map(TurnEvents.Text("mid")).Text).IsEqualTo("mid");
    }

    [Test]
    [Arguments("query")]
    [Arguments("message")]
    [Arguments("idle")]
    public async Task ReadAsync_Should_Tolerate_Unknown_Messages_And_Surface_Query_Failures(string kind)
    {
        var failure = new OpenCodeTransportException("messages failed");
        var type = kind == "idle" ? "idle" : "future";
        var unknown = new UnknownSessionMessageInfo(type, JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["type"] = type }));
        _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(kind == "query" ? Task.FromException<SessionMessageListResponse>(failure) : Task.FromResult(Page([unknown, TurnEvents.StoredUser("msg_prompt")])));
        if (kind == "query")
        {
            var error = await Assert.ThrowsAsync<OpenCodeTransportException>(async () => await Refresh().ReadAsync(CancellationToken.None));
            await Assert.That(error).IsSameReferenceAs(failure);
        }
        else
        {
            var result = await Refresh().ReadAsync(CancellationToken.None);
            await Assert.That(result.Failure).IsNull();
            await Assert.That(result.Open).IsEqualTo(kind == "message");
            await Assert.That(result.Updates).IsEmpty();
        }
    }

    private TurnRefresh Refresh() => new(_fake.Client, Prompt, _fake.Responder(onPermissionRequest: null), _fake.Forms(), _mapper);

    private static IEnumerable<string> Texts(TurnRefreshResult result) => result.Updates.SelectMany(update => update.Contents).OfType<TextContent>().Select(content => content.Text);

    private static SessionMessageListResponse Page(IReadOnlyList<ISessionMessageInfo> messages, string? next = null) => new()
    {
        Status = 200,
        Messages = messages,
        Cursor = new ListCursor { Next = next },
    };
}
