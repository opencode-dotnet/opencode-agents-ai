using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What Microsoft's options give an agent for one run: functions, instructions, and the handover to another agent.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class RunOptionsServerTests(OpenCodeFixture fixture)
{
    internal sealed record Verdict(bool Good);

    private static readonly PermissionRule DenyAll = new() { Action = "*", Resource = "*", Effect = PermissionEffect.Deny };

    /// <summary>
    /// The first agent writes a file and hands over in the same step, also when it has to write a script for that. The scripts of the next agents
    /// are the reasons, so nobody would do anything if a reason got lost. Without a rule for scripts, the model gets the handover as a tool.
    /// </summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task An_Agent_Should_Hand_Over_And_Get_The_Work_Back(bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        await using var fixer = OpenCodeFixture.Agent(client, directory, hooks: null, codeMode, more: options => options.Permissions = codeMode ? options.Permissions : null, id: "fixer");
        await using var reviewer = OpenCodeFixture.Agent(client, directory, hooks: null, codeMode, more: options => options.Permissions = codeMode ? options.Permissions : null, id: "reviewer");
#pragma warning disable MAAIW001 // MAF marks its handoff workflow as experimental.
        var team = AgentWorkflowBuilder.CreateHandoffBuilderWith(fixer).WithHandoff(fixer, reviewer).WithHandoff(reviewer, fixer).Build();
#pragma warning restore MAAIW001
        var again = Script.Of([Script.Write("file.txt", "right")]);
        var review = Script.Of([HandOver(again, codeMode)]);

        await using var run = await InProcessExecution.RunStreamingAsync(team, new ChatMessage(ChatRole.User, Script.Of([Script.Write("file.txt", "wrong " + mark), HandOver(review, codeMode)])));
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        var updates = new List<AgentResponseUpdateEvent>();
        await foreach (var happened in run.WatchStreamAsync(CancellationToken.None))
        {
            if (happened is AgentResponseUpdateEvent update) { updates.Add(update); }
            if (happened is ExecutorFailedEvent { Data: { } error }) { throw new InvalidOperationException("A step of the workflow failed.", error); }
        }

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("right");
        string[] scripts = codeMode ? ["execute"] : [];
        await Assert.That(updates.SelectMany(update => update.Update.Contents.OfType<FunctionCallContent>().Select(call => $"{update.Update.AuthorName} {call.Name}")))
            .IsEquivalentTo(["fixer write", .. scripts.Select(name => "fixer " + name), "fixer handoff_to_1", .. scripts.Select(name => "reviewer " + name), "reviewer handoff_to_1", "fixer write"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        // One for each step that a model has finished: a handover each, and then a write and the last words.
        await Assert.That(updates.SelectMany(update => update.Update.Contents).OfType<UsageContent>()).Count().IsEqualTo(4);
        await Assert.That(updates[^1].Update.AuthorName).IsEqualTo("fixer");
        var prompt = fixture.ModelRequests.First(request => request.Contains($"[fixer used write] path: file.txt, content: wrong {mark}", StringComparison.Ordinal));
        await Assert.That(prompt).Contains("[Result of write]").And.Contains("[fixer] SCRIPT");
    }

    /// <summary>They are gone from the session after the run, with their rules, also when the agent has none of its own.</summary>
    [Test]
    [Arguments(null, true)]
    [Arguments("ALWAYS", false)]
    public async Task A_Run_Should_Have_Functions_And_Instructions_Of_Its_Own(string? own, bool deniesAll)
    {
        using var client = fixture.Server.CreateClient();
        var mark = Guid.NewGuid().ToString("N");
        PermissionRule[] rules = [.. deniesAll ? [DenyAll] : Array.Empty<PermissionRule>(), new PermissionRule { Action = "*_get_stock", Resource = "*", Effect = PermissionEffect.Allow }];
        var skills = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(skills, "guide/SKILL.md", "---\ndescription: guide\n---\n");
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options =>
        {
            options.Instructions = own;
            options.Permissions = rules;
            options.Skills = [skills];
        });
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var place = AIFunctionFactory.Create((string city) => 0, "get_place").AsDeclarationOnly();

        var first = await agent.RunAsync(Script.Of([new Step("get_stock", new { })], [new Step("get_place", new { city = "Oslo" })]), session, Options("ONCE " + mark, AIFunctionFactory.Create(() => 7, "get_stock"), place));

        await Assert.That(OpenCodeFixture.Results(first)).IsEqualTo("7");
        var call = first.Messages[^1].Contents.OfType<FunctionCallContent>().Single();
        await Assert.That($"{call.Name} {call.Arguments!["city"]}").IsEqualTo("get_place Oslo"); // The step sends a city.
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("ONCE " + mark, StringComparison.Ordinal) && request.Contains("The full names of these functions begin with", StringComparison.Ordinal))).IsTrue();
        await Assert.That(string.Concat(await InstructionsAsync(client, session))).IsEqualTo(own ?? "");
        await Assert.That((await client.Sessions.GetSessionClient(session.SessionId!).GetAsync()).Session.Permissions).IsEquivalentTo(rules);

        // The caller has done its part, and the agent goes on in the same conversation.
        var second = await agent.RunAsync([new ChatMessage(ChatRole.Tool, [new FunctionResultContent(call.CallId, "NORTH " + mark)])], session);

        await Assert.That(second.Text).IsEqualTo("done");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains($"[Result of {call.CallId}] NORTH {mark}", StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>The model forgets the answer, so the run has a second turn, which finds the rules of the first one in the session, and adds the skill again.</summary>
    [Test]
    public async Task A_Run_With_A_Second_Turn_Should_Take_All_Its_Rules_Back()
    {
        using var client = fixture.Server.CreateClient();
        var skills = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(skills, "guide/SKILL.md", "---\ndescription: guide\n---\n");
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options => (options.Permissions, options.Skills) = (null, [skills]));
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        await agent.RunAsync("Hello", session);
        await Assert.That(await RulesAsync()).IsEmpty();
        var options = Options("ONCE", new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => 7, "get_stock")));
        options.ResponseFormat = ChatResponseFormat.ForJsonSchema<Verdict>();

        var response = await agent.RunAsync(Script.Of([], [new Step("structured_output", new { good = true })]), session, options);

        await Assert.That(response.Text).IsEqualTo("""{"good":true}""");
        await Assert.That(await RulesAsync()).IsEmpty();

        async Task<IReadOnlyList<PermissionRule>> RulesAsync() => (await client.Sessions.GetSessionClient(session.SessionId!).GetAsync()).Session.Permissions ?? []; // It has run.
    }

    /// <summary>The function beside the handover cancels the run before the step has ended.</summary>
    [Test]
    public async Task A_Run_That_Is_Cancelled_During_A_Handover_Should_Not_Hand_Over()
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        using var never = new SemaphoreSlim(0);
        var handover = AIFunctionFactory.Create((string reasonForHandoff) => 0, "handoff_to_1").AsDeclarationOnly();
        var cancel = AIFunctionFactory.Create(async (CancellationToken token) =>
        {
            await Task.Run(stop.Cancel, CancellationToken.None);
            await never.WaitAsync(token);
        }, "cancel");
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var updates = new List<AgentResponseUpdate>();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
        {
            await foreach (var update in agent.RunStreamingAsync(Script.Of([HandOver("because"), new Step("cancel", new { })]), session, Options("ONCE", handover, cancel), stop.Token)) { updates.Add(update); }
        });

        await Assert.That(updates.SelectMany(update => update.Contents).OfType<FunctionCallContent>().Select(call => call.Name)).DoesNotContain("handoff_to_1");
        await Assert.That(await InstructionsAsync(client, session)).IsEmpty();
        await Assert.That((await agent.RunAsync("Hello", session)).Text).IsEqualTo("done");
    }

    private static ChatClientAgentRunOptions Options(string instructions, params AITool[] tools) => new(new ChatOptions { Instructions = instructions, Tools = tools, AllowMultipleToolCalls = false });

    private static Step HandOver(string reason, bool codeMode = false) => codeMode
        ? Script.Code($"const app = Object.keys(tools).find(name => name.startsWith('app_')); return await tools[app].handoff_to_1({JsonSerializer.Serialize(new { reasonForHandoff = reason })})")
        : new Step("handoff_to_1", new { reasonForHandoff = reason });

    private static async Task<IReadOnlyList<string>> InstructionsAsync(OpenCodeClient client, OpenCodeAgentSession session)
    {
#pragma warning disable OPENCODE001 // The SDK marks a session's instruction entries as experimental.
        return [.. (await client.Experimental.ListSessionInstructionsEntriesAsync(session.SessionId!)).SessionInstructionsEntries.Select(entry => entry.Value.ToString())]; // It has run.
#pragma warning restore OPENCODE001
    }
}
