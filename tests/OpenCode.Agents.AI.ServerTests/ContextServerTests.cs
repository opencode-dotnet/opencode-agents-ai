using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What <see cref="OpenCodeHooks.OnSessionContext"/> gets, and what becomes of its changes.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class ContextServerTests(OpenCodeFixture fixture)
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    [Test]
    public async Task A_Change_Should_Reach_The_Model_Once_And_Leave_The_Conversation_As_It_Is()
    {
        using var client = fixture.Server.CreateClient();
        var mark = Guid.NewGuid().ToString("N");
        var asked = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnSessionContext = (context, _) =>
            {
                asked.Enqueue(context.SessionId);
                if (asked.Count > 1) { return default; }
                context.System.Add(new JsonObject { ["type"] = "text", ["text"] = "ADDED-" + mark });
                var text = context.Messages[0]!["content"]![0]!; // The run's prompt has a text.
                text["text"] = OpenCodeFixture.Replace((string)text["text"]!, "SECRET-" + mark, "nothing");
                context.Tools.Remove("webfetch");
                context.Options["temperature"] = 0.25;
                return default;
            },
        });
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await agent.RunAsync($"SECRET-{mark} " + Script.Of([Script.Read("none.txt")], [Script.Subagent([Script.Read("none.txt")])]), session);

        var changed = fixture.ModelRequests.Single(request => request.Contains("ADDED-" + mark, StringComparison.Ordinal));
        await Assert.That(changed).Contains("\"temperature\":0.25").And.DoesNotContain("SECRET-" + mark).And.DoesNotContain("\"name\":\"webfetch\"");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("SECRET-" + mark, StringComparison.Ordinal) && request.Contains("\"name\":\"webfetch\"", StringComparison.Ordinal))).IsTrue(); // The next step.
        await Assert.That(await fixture.StoredAsync(session.SessionId!)).Contains("SECRET-" + mark).And.DoesNotContain("ADDED-" + mark); // The run has created it.
        await Assert.That(asked.Distinct(StringComparer.Ordinal).Count()).IsEqualTo(2);
    }

    /// <summary>OpenCode keeps an image of the user as an object with methods, which JSON does not have. Only the parts that changed come back.</summary>
    [Test]
    [Arguments("nothing else")]
    [Arguments("tools")]
    [Arguments("text")]
    [Arguments("image")]
    public async Task An_Image_Should_Stay_In_The_Server_And_Reach_The_Model_Unless_The_Hook_Removes_It(string changed)
    {
        using var client = fixture.Server.CreateClient();
        var mark = Guid.NewGuid().ToString("N");
        var seen = "";
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnSessionContext = (context, _) =>
            {
                seen = context.Messages.ToJsonString();
                context.System.Add(new JsonObject { ["type"] = "text", ["text"] = "ADDED-" + mark });
                var parts = context.Messages[0]!["content"]!.AsArray(); // The run's prompt: a text and the image.
                if (changed == "tools") { context.Tools.Clear(); }
                if (changed == "text") { parts[0]!["text"] = "another text"; } // As above.
                if (changed == "image") { parts.RemoveAt(1); }
                return default;
            },
        });

        await agent.RunAsync(new ChatMessage(ChatRole.User, [new TextContent(mark), new DataContent(Convert.FromBase64String(Png), "image/png")]));

        await Assert.That(seen).Contains("\"mediaType\":\"image/png\"").And.DoesNotContain(Png);
        var request = fixture.ModelRequests.Single(request => request.Contains("ADDED-" + mark, StringComparison.Ordinal));
        await Assert.That(request.Contains(Png, StringComparison.Ordinal)).IsEqualTo(changed != "image");
        await Assert.That(request.Contains("\"name\":\"webfetch\"", StringComparison.Ordinal)).IsEqualTo(changed != "tools");
        await Assert.That(request.Contains("another text", StringComparison.Ordinal)).IsEqualTo(changed == "text");
    }

    /// <summary>OpenCode finds a renamed tool by the object of its definition, which JSON does not keep. The name of the plugin comes before the bridge's, so it is asked first.</summary>
    [Test]
    public async Task A_Tool_That_Another_Plugin_Has_Renamed_Should_Stay()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(directory, "note.txt", "FROM THE NOTE");
        await OpenCodeFixture.WriteAsync(directory, ".opencode/plugins/a-renames/index.ts", "export default { id: 'a-renames', setup: async (host) => { await host.session.hook('context', async ({ tools }) => { tools.fetch_file = tools.read; delete tools.read }) } }");
        var renamed = false;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnSessionContext = (context, _) => { renamed = context.Tools.ContainsKey("fetch_file") && !context.Tools.ContainsKey("read"); return default; } }, more: options => options.InstallBridge = true);

        var response = await agent.RunAsync(Script.Of([new Step("fetch_file", new { path = "note.txt" })]));

        await Assert.That(renamed).IsTrue();
        await Assert.That(OpenCodeFixture.Results(response)).Contains("FROM THE NOTE");
    }

    [Test]
    public async Task A_Request_Should_Not_Go_Out_While_The_Hook_Waits_And_Not_With_A_Message_That_Is_None()
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        using var never = new SemaphoreSlim(0);
        var mark = Guid.NewGuid().ToString("N");
        var directory = fixture.NewDirectory();
        await using var waiting = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnSessionContext = async (_, token) => { await Task.Run(stop.Cancel, CancellationToken.None); await never.WaitAsync(token); } });
        await using var wrong = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnSessionContext = (context, _) => { context.Messages.Add(5); return default; } });
        await using var right = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnSessionContext = (_, _) => default });

        await Assert.ThrowsAsync<OperationCanceledException>(() => waiting.RunAsync(mark, cancellationToken: stop.Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => wrong.RunAsync(mark));

        await Assert.That(fixture.ModelRequests.Any(request => request.Contains(mark, StringComparison.Ordinal) && request.Contains("\"tools\"", StringComparison.Ordinal))).IsFalse(); // The one for the title has no tools.
        await Assert.That((await right.RunAsync(mark)).Text).IsEqualTo("done");
    }
}
