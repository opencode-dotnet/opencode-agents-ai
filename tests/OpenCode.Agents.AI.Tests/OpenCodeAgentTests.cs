using Microsoft.Agents.AI;
using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests;

public sealed class OpenCodeAgentTests
{
    [Test]
    public async Task CreateSessionAsync_Should_Create_No_OpenCode_Session()
    {
        var fake = new FakeOpenCode();
        await using var agent = new OpenCodeAgent(fake.Client);

        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await Assert.That(session.SessionId).IsNull();
        await fake.Sessions.DidNotReceive().CreateSessionAsync(Arg.Any<SessionCreateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task GetService_Should_Return_Provider_Metadata_Named_Opencode()
    {
        await using var agent = new OpenCodeAgent(new FakeOpenCode().Client);

        var metadata = (AIAgentMetadata?)agent.GetService(typeof(AIAgentMetadata));

        await Assert.That(metadata).IsNotNull();
        await Assert.That(metadata?.ProviderName).IsEqualTo("opencode");
    }

    /// <summary>A new session gets its ID during its first run, so the second run must also notice the same object.</summary>
    [Test]
    [Arguments(null)]
    [Arguments(FakeOpenCode.SessionId)]
    public async Task A_Second_Run_In_A_Session_Should_Be_Refused_Until_The_First_One_Has_Ended(string? id)
    {
        var fake = new FakeOpenCode();
        await using var agent = new OpenCodeAgent(fake.Client);
        await using var other = new OpenCodeAgent(fake.Client);
        var session = id is null ? await agent.CreateSessionAsync() : await agent.CreateSessionAsync(id);
        var first = agent.RunStreamingAsync("first", session).GetAsyncEnumerator();
        await first.MoveNextAsync();

        await Assert.That(() => other.RunAsync("second", session)).Throws<InvalidOperationException>().WithMessageContaining($"The OpenCode session '{FakeOpenCode.SessionId}' is in use by another run", StringComparison.Ordinal);
        await Assert.That(async () => await other.RunAsync("second", await other.CreateSessionAsync(FakeOpenCode.SessionId))).Throws<InvalidOperationException>();
        await fake.Session.Received(1).PromptAsync(Arg.Any<SessionPromptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());

        await first.DisposeAsync();
        fake.Emit(TurnEvents.Connected());
        await other.RunAsync("second", session);
    }

    [Test]
    public async Task DisposeAsync_Should_Dispose_The_Client_Only_When_Owned()
    {
        var owned = new FakeOpenCode().Client;
        var borrowed = new FakeOpenCode().Client;

        await ((OpenCodeAgent)owned.AsAIAgent(ownsClient: true)).DisposeAsync();
        await ((OpenCodeAgent)owned.AsAIAgent(new OpenCodeAgentOptions(), ownsClient: true)).DisposeAsync();
        await new OpenCodeAgent(borrowed).DisposeAsync();

        var calls = owned.ReceivedCalls().Where(call => call.GetMethodInfo().Name == "Dispose").ToList();
        await Assert.That(calls.Count).IsEqualTo(2);
        await Assert.That(calls[0].GetArguments()).IsEquivalentTo(new object?[] { true }, TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(borrowed.ReceivedCalls().Where(call => call.GetMethodInfo().Name == "Dispose")).IsEmpty();
    }

    [Test]
    public async Task Constructor_Should_Use_The_Default_Name_And_Description()
    {
        await using var agent = new OpenCodeAgent(new FakeOpenCode().Client);

        await Assert.That(agent.Name).IsEqualTo("OpenCode Agent");
        await Assert.That(agent.Description).IsEqualTo("An AI agent powered by OpenCode");
    }
}
