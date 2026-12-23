using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What OpenCode asks its user, in an application that answers no forms.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class FormServerTests(OpenCodeFixture fixture)
{
    /// <summary>Nobody has ever chosen a search provider on this server, so OpenCode asks before it searches. The form is cancelled, so no search leaves the machine.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Run_Should_Go_On_Without_A_Web_Search_That_Nobody_Allowed(bool subagent)
    {
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        var query = Guid.NewGuid().ToString("N");
        var search = new Step("websearch", new { query });
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, loggerFactory: logger);

        var response = await agent.RunAsync(Script.Of([subagent ? Script.Subagent([search]) : search]));

        await Assert.That(response.Text).EndsWith("done");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains(query, StringComparison.Ordinal) && request.Contains("Web search cancelled", StringComparison.Ordinal))).IsTrue();
        var (level, message) = logger.Entries.Single();
        await Assert.That(level).IsEqualTo(LogLevel.Warning);
        await Assert.That(message).Contains("\"websearch\": { \"provider\": \"random\" }").And.Contains("OnFormRequest");
    }
}
