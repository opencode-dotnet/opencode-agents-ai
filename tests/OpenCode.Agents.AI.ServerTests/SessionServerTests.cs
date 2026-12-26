using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What a web application relies on: one agent for all of its users, and sessions that it saves.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class SessionServerTests(OpenCodeFixture fixture)
{
    /// <summary>Their functions run at the same time, and then both questions are open. For the second user, a subagent asks.</summary>
    [Test]
    public async Task One_Agent_Should_Keep_Two_Users_Apart_That_Work_At_The_Same_Time()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var user = new AsyncLocal<string?>();
        using var met = new SemaphoreSlim(0);
        var count = 0;
        var asked = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options =>
        {
            options.Tools = [AIFunctionFactory.Create(async () => { await MeetAsync(); return "I am " + user.Value; }, "who_am_i")];
            options.Permissions = [.. options.Permissions ?? [], new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Ask }];
            options.OnPermissionRequest = async (request, _) =>
            {
                asked[request.Resources[0]] = user.Value;
                await MeetAsync();
                return user.Value == "ada" ? new() { Decision = PermissionReply.Once } : new() { Decision = PermissionReply.Reject, Message = "not for " + user.Value };
            };
        });

        var answers = await Task.WhenAll(RunAsync("ada", Script.Write("ada.txt")), RunAsync("bob", Script.Subagent([Script.Write("bob.txt")])));

        await Assert.That(asked).IsEquivalentTo(new Dictionary<string, string?>(StringComparer.Ordinal) { ["ada.txt"] = "ada", ["bob.txt"] = "bob" });
        await Assert.That(answers[0]).Contains("I am ada").And.DoesNotContain("I am bob");
        await Assert.That(answers[1]).Contains("I am bob").And.DoesNotContain("I am ada");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "ada.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "bob.txt")).IsNull();

        // Each one waits for the other user.
        async Task MeetAsync()
        {
            if (Interlocked.Increment(ref count) % 2 == 0) { met.Release(2); }
            if (!await met.WaitAsync(OpenCodeFixture.HangGuard)) { throw new TimeoutException("The other user did not come."); }
        }

        async Task<string> RunAsync(string name, Step write)
        {
            user.Value = name;
            return OpenCodeFixture.Results(await agent.RunAsync(Script.Of([new Step("who_am_i", new { })], [write])));
        }
    }

    /// <summary>As in another process: a new client, a new agent, and only the text of the saved session.</summary>
    [Test]
    public async Task A_Saved_Session_Should_Go_On_With_A_New_Agent()
    {
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        string saved;
        using (var client = fixture.Server.CreateClient())
        await using (var agent = OpenCodeFixture.Agent(client, directory, hooks: null))
        {
            var session = await agent.CreateSessionAsync();
            await agent.RunAsync("FIRST " + mark, session);
            saved = (await agent.SerializeSessionAsync(session)).GetRawText();
        }

        using var newClient = fixture.Server.CreateClient();
        await using var newAgent = OpenCodeFixture.Agent(newClient, directory, hooks: null);
        using var state = JsonDocument.Parse(saved);
        await newAgent.RunAsync("SECOND " + mark, await newAgent.DeserializeSessionAsync(state.RootElement));

        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("FIRST " + mark, StringComparison.Ordinal) && request.Contains("SECOND " + mark, StringComparison.Ordinal))).IsTrue();
    }
}
