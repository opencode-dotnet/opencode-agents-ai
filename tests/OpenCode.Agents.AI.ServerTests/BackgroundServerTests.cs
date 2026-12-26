using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using AgentResponse = Microsoft.Agents.AI.AgentResponse;

namespace OpenCode.Agents.AI.ServerTests;

#pragma warning disable MEAI001 // The framework marks its continuation tokens as experimental.
/// <summary>An answer that the application fetches later. What a restart of the server leaves of it is in <see cref="CrashServerTests"/>.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class BackgroundServerTests(OpenCodeFixture fixture)
{
    /// <summary>The second application has nothing but the JSON of the session and of the token. A question has waited in between.</summary>
    [Test]
    public async Task An_Answer_Should_Be_Fetched_By_Another_Application()
    {
        var directory = fixture.NewDirectory();
        var types = AgentAbstractionsJsonUtilities.DefaultOptions;
        JsonElement savedSession;
        string savedToken;
        using (var client = fixture.Server.CreateClient())
        {
            await using var first = Asking(client, directory, _ => throw new InvalidOperationException("Nobody asks the first application."));
            var session = await first.CreateSessionAsync();
            var sent = await first.RunAsync(Script.Of([Script.Write("file.txt")]), session, new AgentRunOptions { AllowBackgroundResponses = true });
            await Assert.That(sent.Text).IsEqualTo("");
            savedSession = await first.SerializeSessionAsync(session);
            savedToken = JsonSerializer.Serialize(sent.ContinuationToken, types);
        }

        using var other = fixture.Server.CreateClient();
        var asked = new ConcurrentQueue<string>();
        await using var second = Asking(other, directory, request =>
        {
            asked.Enqueue(request.Action);
            return new SessionPermissionReplyRequest { Decision = PermissionReply.Once };
        });
        var restored = await second.DeserializeSessionAsync(savedSession);

        var responses = await FetchAsync(second, restored, JsonSerializer.Deserialize<ResponseContinuationToken>(savedToken, types));

        await Assert.That(asked).IsEquivalentTo(["edit"]);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("written");
        var answer = responses[^1];
        await Assert.That(answer.Text).IsEqualTo("done");
        await Assert.That(answer.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Select(call => call.Name)).IsEquivalentTo(["write"]);
        await Assert.That(answer.Usage).IsNotNull();
        await Assert.That(responses.Take(responses.Count - 1).Select(response => response.Usage)).ContainsOnly(usage => usage is null);
    }

    /// <summary>A person has to decide and is not there. Neither the application nor a caller that goes away decides for them.</summary>
    [Test]
    [Arguments("throws")]
    [Arguments("is cancelled")]
    public async Task A_Question_Should_Stay_Open_When_The_Callback(string how)
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        using var never = new SemaphoreSlim(0);
        var directory = fixture.NewDirectory();
        var decided = false;
        var notYet = new TimeoutException("Nobody has decided yet.");
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options =>
        {
            options.Permissions = [new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Ask }];
            options.OnPermissionRequest = async (_, _) =>
            {
                if (decided) { return new SessionPermissionReplyRequest { Decision = PermissionReply.Once }; }
                if (how == "throws") { throw notYet; }
                await Task.Run(stop.Cancel, CancellationToken.None);
                await never.WaitAsync(OpenCodeFixture.HangGuard, CancellationToken.None);
                throw notYet;
            };
        });
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var sent = await agent.RunAsync(Script.Of([Script.Write("one.txt"), Script.Write("two.txt")]), session, new AgentRunOptions { AllowBackgroundResponses = true });
        var waiting = client.Sessions.GetSessionClient(session.SessionId!); // It has run.
        for (var clock = Stopwatch.StartNew(); (await waiting.ListRequestsAsync()).Requests.Count < 2;)
        {
            if (clock.Elapsed > OpenCodeFixture.HangGuard) { throw new TimeoutException("The two questions never came."); }
        }

        var poll = () => agent.RunAsync(session, new AgentRunOptions { ContinuationToken = sent.ContinuationToken }, stop.Token);

        if (how == "throws") { await Assert.That(await Assert.ThrowsAsync<TimeoutException>(poll)).IsSameReferenceAs(notYet); }
        else { await Assert.ThrowsAsync<OperationCanceledException>(poll); }
        await Assert.That((await waiting.ListRequestsAsync()).Requests).Count().IsEqualTo(2);
        decided = true;
        await Assert.That((await FetchAsync(agent, session, sent.ContinuationToken))[^1].Text).IsEqualTo("done");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "two.txt")).IsEqualTo("written");
    }

    /// <summary>The turn has ended, and only the shell goes on. A user must not get an error for work that lives.</summary>
    [Test]
    public async Task A_Shell_That_Works_In_The_Background_Should_Keep_The_Answer_Open()
    {
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, loggerFactory: logger);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var response = await agent.RunAsync(Script.Of([Script.BackgroundShell("sleep 60")]), session, new AgentRunOptions { AllowBackgroundResponses = true });
        for (var (clock, looks) = (Stopwatch.StartNew(), 0); looks < 2;)
        {
            if (clock.Elapsed > OpenCodeFixture.HangGuard) { throw new TimeoutException("The turn never ended."); }
            response = await agent.RunAsync(session, new AgentRunOptions { ContinuationToken = response.ContinuationToken });
            await Assert.That(response.ContinuationToken).IsNotNull();
            if (response.Text == "done") { looks++; }
        }

#pragma warning disable OPENCODE001 // The SDK marks its job list and job cancellation as experimental.
        var job = (await client.Experimental.ListJobsAsync(new ExperimentalJobListRequest { SessionId = session.SessionId })).Jobs.OfType<JobShell>().Single();
        await client.Experimental.CancelJobAsync(job.Id);
#pragma warning restore OPENCODE001

        // The model answers once more, to the notice that the shell has ended.
        var answer = (await FetchAsync(agent, session, response.ContinuationToken))[^1];
        await Assert.That(answer.Messages.Select(message => message.Text).Where(text => text.Length != 0)).IsEquivalentTo(["done", "done"]);
        await Assert.That(logger.Entries).IsEmpty();
    }

    private static OpenCodeAgent Asking(OpenCodeClient client, string directory, Func<PermissionRequest, SessionPermissionReplyRequest> decide) => OpenCodeFixture.Agent(client, directory, hooks: null, more: options =>
    {
        options.Permissions = [new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Ask }];
        options.OnPermissionRequest = (request, _) => new(decide(request));
    });

    /// <summary>Asks for the answer until it is whole, and returns every response.</summary>
    internal static async Task<IReadOnlyList<AgentResponse>> FetchAsync(OpenCodeAgent agent, AgentSession session, ResponseContinuationToken? token)
    {
        var responses = new List<AgentResponse>();
        for (var clock = Stopwatch.StartNew(); token is not null; token = responses[^1].ContinuationToken)
        {
            if (clock.Elapsed > OpenCodeFixture.HangGuard) { throw new TimeoutException("The answer never came."); }
            responses.Add(await agent.RunAsync(session, new AgentRunOptions { ContinuationToken = token }));
        }

        return responses;
    }
}
#pragma warning restore MEAI001
