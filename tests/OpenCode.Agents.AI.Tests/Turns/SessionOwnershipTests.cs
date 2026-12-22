using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Tests.Turns;

public sealed class SessionOwnershipTests
{
    private readonly FakeOpenCode _fake = new();

    [Test]
    [Arguments(FakeOpenCode.SessionId, true)]
    [Arguments(null, false)]
    public async Task OwnsAsync_Should_Follow_The_Parents_And_Ask_Once_Per_Session(string? topParent, bool owned)
    {
        var middle = _fake.AddSession("ses_middle", topParent);
        var child = _fake.AddSession("ses_child", "ses_middle");
        var ownership = new SessionOwnership(_fake.Sessions, FakeOpenCode.SessionId);

        foreach (var id in new[] { "ses_child", "ses_child", "ses_middle" })
        {
            await Assert.That(await ownership.OwnsAsync(id, CancellationToken.None)).IsEqualTo(owned);
        }

        await Assert.That(await ownership.OwnsAsync(FakeOpenCode.SessionId, CancellationToken.None)).IsTrue();
        await child.Received(1).GetAsync(null, CancellationToken.None);
        await middle.Received(1).GetAsync(null, CancellationToken.None);
        await _fake.Session.DidNotReceive().GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments("ses_child")]
    [Arguments("ses_middle")]
    public async Task OwnsAsync_Should_Ask_Again_After_A_Failed_Lookup(string failing)
    {
        _fake.AddSession("ses_middle", FakeOpenCode.SessionId);
        _fake.AddSession("ses_child", "ses_middle");
        var client = _fake.Sessions.GetSessionClient(failing);
        var found = await client.GetAsync();
        client.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<SessionResponse>(new OpenCodeTransportException("lookup failed")), _ => Task.FromResult(found));
        var ownership = new SessionOwnership(_fake.Sessions, FakeOpenCode.SessionId);

        await Assert.That(await ownership.OwnsAsync("ses_child", CancellationToken.None)).IsFalse();
        await Assert.That(await ownership.OwnsAsync("ses_child", CancellationToken.None)).IsTrue();
    }

    [Test]
    public async Task OwnsOrFailsAsync_Should_Tell_A_Deleted_Session_From_A_Failed_Lookup()
    {
        _fake.DeleteSession("ses_deleted");
        _fake.AddSession("ses_child", FakeOpenCode.SessionId).GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionResponse>(new OpenCodeTransportException("lookup failed")));
        var ownership = new SessionOwnership(_fake.Sessions, FakeOpenCode.SessionId);

        await Assert.That(await ownership.OwnsOrFailsAsync("ses_deleted", CancellationToken.None)).IsFalse();
        await Assert.That(async () => await ownership.OwnsOrFailsAsync("ses_child", CancellationToken.None)).Throws<OpenCodeTransportException>();
    }
}
