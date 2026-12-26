using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>An answer in the form that the caller asked for, <c>RunAsync&lt;T&gt;</c>.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class AnswerServerTests(OpenCodeFixture fixture)
{
    private const string Leaf = """{"name":"leaf","children":[]}""";
    private const string Tree = """{"name":"root","children":[{"name":"leaf","children":[]}]}""";
    /// <summary>A type that contains itself switches OpenCode's own check of the input off.</summary>
    private const string Wrong = """{"name":"root","children":[{"children":[]}]}""";

    internal sealed record Node(string Name, IReadOnlyList<Node> Children);

    [JsonPolymorphic, JsonDerivedType(typeof(Circle), "circle")]
    internal abstract record Shape;
    internal sealed record Circle(int Radius) : Shape;

    /// <summary>With Code Mode the model reaches the function only through a script.</summary>
    [Test]
    [MatrixDataSource]
    public async Task RunAsync_Should_Give_The_Answer_In_The_Form_Of_The_Type([Matrix("at once", "after a correction", "after a reminder")] string when, [Matrix(true, false)] bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, codeMode);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        await agent.RunAsync("Hello", session);
        var before = await RulesAsync(client, session);

        var response = await agent.RunAsync<Node>(Script.Of(when switch
        {
            "at once" => [[Answer(Tree, codeMode)]],
            "after a correction" => [[Answer(Wrong, codeMode)], [Answer(Tree, codeMode)]],
            _ => [[], [Answer(Tree, codeMode)]],
        }), session);

        await Assert.That(response.Result.Children.Single().Name).IsEqualTo("leaf");
        await Assert.That(response.Text).IsEqualTo(Tree);
        // The script is the model's own, so the caller sees it. The call of the function itself is the package's.
        var tries = when == "after a correction" ? 2 : 1;
        await Assert.That(Calls(response)).IsEquivalentTo(codeMode ? Enumerable.Repeat("execute", tries) : []);
        await Assert.That(await RulesAsync(client, session)).IsEqualTo(before);
    }

    /// <summary>The package asks for the answer in the run's prompt, and once more when the model forgets it. The application's hook sees only its own prompt.</summary>
    [Test]
    public async Task A_Hook_For_Prompts_Should_Not_See_The_Request_For_The_Answer()
    {
        using var client = fixture.Server.CreateClient();
        var seen = new ConcurrentQueue<string>();
        var script = Script.Of([], [Answer(Tree)]);
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks { OnSessionPrompt = (prompt, _) => { seen.Enqueue(prompt.Text); return default; } });

        var response = await agent.RunAsync<Node>(script);

        await Assert.That(response.Result.Name).IsEqualTo("root");
        await Assert.That(seen).IsEquivalentTo([script]);
    }

    /// <summary>The agent has answered already, and the hook sends it back to work.</summary>
    [Test]
    public async Task RunAsync_Should_Give_The_Last_Answer_When_A_Hook_Lets_The_Agent_Go_On()
    {
        using var client = fixture.Server.CreateClient();
        var idles = 0;
#pragma warning disable OPENCODE001 // The hook is marked as experimental.
        var hooks = new OpenCodeHooks
        {
            OnSessionIdle = async (idle, token) =>
            {
                if (++idles == 1) { await client.Sessions.GetSessionClient(idle.SessionId).AddSyntheticMessageAsync(new SessionSyntheticRequest { Text = Script.Of([Answer(Tree)]) }, cancellationToken: token); }
            },
        };
#pragma warning restore OPENCODE001
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks);

        var response = await agent.RunAsync<Node>(Script.Of([Answer(Leaf)]));

        await Assert.That(response.Text).IsEqualTo(Tree);
        await Assert.That(response.Result.Name).IsEqualTo("root");
    }

    [Test]
    public async Task RunAsync_Should_Fail_When_The_Model_Gives_No_Answer()
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null);
        var session = await agent.CreateSessionAsync();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync<Node>(Script.Of([Answer(Wrong)]), session));

        await Assert.That(failure?.Message).IsEqualTo("The model did not give the answer in the form that was asked for, also after a reminder. The end of its text: \"donedone\"");
        await Assert.That((await agent.RunAsync("Hello", session)).Text).IsEqualTo("done");
    }

    /// <summary>The user wants to be asked about everything, and looks at every tool. The script that calls the function is the model's, so they see it.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task Nobody_Should_Be_Asked_About_The_Packages_Own_Function(bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var asked = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = (call, _) => Note(call.Tool),
            OnToolExecuteAfter = (call, _) => Note(call.Tool),
            OnPermissionEvaluate = (permission, _) => Note(permission.Action),
        }, more: options =>
        {
            options.Permissions = [new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Ask }, new PermissionRule { Action = "execute", Resource = "*", Effect = codeMode ? PermissionEffect.Ask : PermissionEffect.Deny }];
            options.OnPermissionRequest = (request, _) =>
            {
                asked.Enqueue(request.Action);
                return new(new SessionPermissionReplyRequest { Decision = PermissionReply.Once });
            };
        });

        var updates = new List<AgentResponseUpdate>();
        await foreach (var update in agent.RunStreamingAsync(Script.Of([Script.Write("file.txt")], [Answer(Tree, codeMode)]), options: new AgentRunOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema<Node>() })) { updates.Add(update); }

        string[] scripts = codeMode ? ["execute"] : [];
        await Assert.That(asked.Distinct(StringComparer.Ordinal)).IsEquivalentTo(["write", "edit", .. scripts]);
        await Assert.That(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>().Select(call => call.Name)).IsEquivalentTo(["write", .. scripts]);
        await Assert.That(updates.SelectMany(update => update.Contents).OfType<FunctionResultContent>()).Count().IsEqualTo(1 + scripts.Length);
        await Assert.That(string.Concat(updates.Select(update => update.Text))).IsEqualTo(Tree);
        await Assert.That(string.Concat(updates.SelectMany(update => update.Contents).OfType<TextReasoningContent>().Select(content => content.Text))).IsEqualTo("done");

        ValueTask Note(string name)
        {
            asked.Enqueue(name);
            return default;
        }
    }

    [Test]
    public async Task A_Session_That_Denies_Everything_Should_Allow_Only_The_Answer_And_Only_In_The_Run()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.Permissions = [new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny }]);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var response = await agent.RunAsync<Node>(Script.Of([Script.Write("file.txt")], [Answer(Tree)]), session);

        await Assert.That(response.Text).IsEqualTo(Tree);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
        await Assert.That(await RulesAsync(client, session)).IsEqualTo("*=deny");
    }

    [Test]
    public async Task An_Answer_Of_A_Subagent_Should_Not_Count()
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null);

        var response = await agent.RunAsync<Node>(Script.Of([Script.Subagent([Answer(Leaf)])], [Answer(Tree)]));

        await Assert.That(response.Text).IsEqualTo(Tree);
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("Only the agent that started you can call this tool", StringComparison.Ordinal))).IsTrue();
    }

    [Test]
    public async Task A_Function_Of_The_Application_With_The_Same_Name_Should_Stay_Its_Own()
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options => options.Tools = [AIFunctionFactory.Create(() => "from the application", "structured_output")]);

        var response = await agent.RunAsync<Node>(Script.Of([new Step("structured_output", new { })], [Answer(Tree, name: "structured_output_2")]));

        await Assert.That(response.Text).IsEqualTo(Tree);
        await Assert.That(OpenCodeFixture.Results(response)).IsEqualTo("from the application");
    }

    [Test]
    [Arguments("cancelled")]
    [Arguments("stopped by a hook")]
    public async Task A_Run_That_Is_Stopped_Should_Leave_Nothing_Of_Its_Answer(string how)
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                if (call.Tool != "write") { return; }
                if (how == "stopped by a hook") { throw new OpenCodeToolException("Not here."); }
                await Task.Run(stop.Cancel, CancellationToken.None);
                token.ThrowIfCancellationRequested();
            },
        }, more: options => options.Permissions = [new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny }, new PermissionRule { Action = "write", Resource = "*", Effect = PermissionEffect.Allow }]);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await Assert.ThrowsAsync<Exception>(() => agent.RunAsync<Node>(Script.Of([Script.Write("file.txt")]), session, cancellationToken: stop.Token));

        await Assert.That(await RulesAsync(client, session)).IsEqualTo("*=deny write=allow");
        await Assert.That((await agent.RunAsync("Hello", session)).Text).IsEqualTo("done");
        await Assert.That((await agent.RunAsync<Node>(Script.Of([Answer(Tree)]), session)).Text).IsEqualTo(Tree);
    }

    /// <summary>.NET reads the name of the type only as the first property, and OpenCode has the answer in its hands before.</summary>
    [Test]
    public async Task RunAsync_Should_Give_An_Object_Of_A_Polymorphic_Type()
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null);

        var response = await agent.RunAsync<Shape>(Script.Of([Answer("""{"radius":2,"$type":"circle"}""")], [Answer("""{"$type":"circle","radius":2}""")]));

        await Assert.That(response.Result).IsEqualTo(new Circle(2));
    }

    /// <summary>The connection of the function opens after the rule is in the session.</summary>
    [Test]
    public async Task A_Run_That_Cannot_Start_Should_Take_Its_Rule_Back()
    {
        using var client = fixture.Bare.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default }, more: options => options.Permissions = [new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny }]);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync<Node>("Hello", session)); // This server has no bridge for the hook.

        await Assert.That(await RulesAsync(client, session)).IsEqualTo("*=deny");
    }

    /// <summary>The framework puts a list into an object, and its references lead nowhere.</summary>
    [Test]
    public async Task RunAsync_Should_Give_A_List()
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null);

        var response = await agent.RunAsync<IReadOnlyList<Node>>(Script.Of([Answer("{\"data\":[" + Wrong + "]}")], [Answer("{\"data\":[" + Tree + "]}")]));

        await Assert.That(response.Result.Single().Children.Single().Name).IsEqualTo("leaf");
    }

    private static Step Answer(string json, bool codeMode = false, string name = "structured_output") => codeMode
        ? Script.Code($"const app = Object.keys(tools).find(name => name.startsWith('app_')); return await tools[app].{name}({json})")
        : new Step(name, JsonSerializer.Deserialize<JsonElement>(json));

    private static IEnumerable<string> Calls(Microsoft.Agents.AI.AgentResponse response) => response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Select(call => call.Name);

    private static async Task<string> RulesAsync(OpenCodeClient client, OpenCodeAgentSession session) =>
        string.Join(' ', ((await client.Sessions.GetSessionClient(session.SessionId!).GetAsync()).Session.Permissions ?? []).Select(rule => $"{rule.Action}={rule.Effect.Value}")); // It has run.
}
