using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What an application builds with the agent in Microsoft's own packages. A new version of them must not break it without a word.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class WorkflowServerTests(OpenCodeFixture fixture)
{
    internal sealed record Review(string Verdict);

    /// <summary>The first try is wrong, so the .NET step sends the work back. The reviewer must not get what the others said.</summary>
    [Test]
    public async Task A_Workflow_Should_Loop_Back_To_The_Same_Session_And_Show_All_Steps_In_One_Trace()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        var spans = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.Contains("Microsoft.Agents.AI", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = spans.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        await using var writer = OpenCodeFixture.Agent(client, directory, hooks: null, id: "write-" + mark);
        await using var reviewer = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.Instructions = "REVIEWER " + mark, id: "review-" + mark);
        ExecutorBinding write = writer.AsBuilder().UseOpenTelemetry().Build();
        ExecutorBinding review = reviewer.AsBuilder().UseOpenTelemetry().Build();
        var check = new Check(directory, write.Id, review.Id);
        var workflow = new WorkflowBuilder(write).AddEdge(write, check).AddEdge(check, write).AddEdge(check, review).WithOpenTelemetry().Build();

        await using var run = await InProcessExecution.RunStreamingAsync(workflow, new ChatMessage(ChatRole.User, "FIRST TASK " + Script.Of([Script.Write("file.txt", "wrong")])));
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        var events = await WatchAsync(run);

        await Assert.That(events.OfType<AgentResponseUpdateEvent>().Select(update => update.ExecutorId).Distinct(StringComparer.Ordinal)).IsEquivalentTo([write.Id, review.Id]);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("right");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("REVIEWER " + mark, StringComparison.Ordinal) && request.Contains("FIRST TASK", StringComparison.Ordinal))).IsFalse();
        var agents = spans.Where(span => ((string?)span.GetTagItem("gen_ai.agent.name"))?.EndsWith(mark, StringComparison.Ordinal) is true).ToList();
        await Assert.That(agents.Select(span => span.TraceId).Distinct()).Count().IsEqualTo(1);
        // The writer twice in one session, and the reviewer in its own.
        await Assert.That(agents.GroupBy(span => (string?)span.GetTagItem("gen_ai.conversation.id"), StringComparer.Ordinal).Select(session => session.Count())).IsEquivalentTo([2, 1]);
    }

    /// <summary>As after a restart of the application: new objects with the same IDs, and only the checkpoint.</summary>
    [Test]
    public async Task A_Workflow_That_Goes_On_From_A_Checkpoint_Should_Keep_The_Agents_Session()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var checkpoints = CheckpointManager.CreateInMemory();
        var environment = InProcessExecution.Lockstep.WithCheckpointing(checkpoints);
        var mark = Guid.NewGuid().ToString("N");
        IReadOnlyList<WorkflowEvent> events;
        await using (var before = OpenCodeFixture.Agent(client, directory, hooks: null, id: "write"))
        await using (var run = await environment.RunStreamingAsync(Loop(before, directory), new ChatMessage(ChatRole.User, $"FIRST {mark} " + Script.Of([Script.Write("file.txt", "wrong")]))))
        {
            await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
            events = await WatchAsync(run, async step => step is SuperStepCompletedEvent && await OpenCodeFixture.ReadAsync(directory, "file.txt") is not null);
        }

        await using var after = OpenCodeFixture.Agent(client, directory, hooks: null, id: "write");
        await using var resumed = await environment.ResumeStreamingAsync(Loop(after, directory), ((SuperStepCompletedEvent)events[^1]).CompletionInfo!.Checkpoint!); // The first run saves one with each step.
        await WatchAsync(resumed);

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("right");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("FIRST " + mark, StringComparison.Ordinal) && request.Contains(Check.Again, StringComparison.Ordinal))).IsTrue();
    }

    /// <summary>A workflow gives its agents no run options, so an application adds the form of the answer with middleware.</summary>
    [Test]
    public async Task Middleware_Should_Give_An_Agent_In_A_Workflow_The_Form_Of_Its_Answer()
    {
        using var client = fixture.Server.CreateClient();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null);
        var typed = agent.AsBuilder().Use((messages, session, _, next, token) => next(messages, session, new AgentRunOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema<Review>() }, token)).Build();

        await using var run = await InProcessExecution.RunStreamingAsync(new WorkflowBuilder(typed).Build(), new ChatMessage(ChatRole.User, Script.Of([new Step("structured_output", new { verdict = "good" })])));
        await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
        var answer = string.Concat((await WatchAsync(run)).OfType<AgentResponseUpdateEvent>().Select(update => update.Update.Text));

        await Assert.That(JsonSerializer.Deserialize<Review>(answer, JsonSerializerOptions.Web)).IsEqualTo(new Review("good"));
    }

    [Test]
    public async Task An_Agent_Should_Be_A_Function_Of_Another_One()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var helper = OpenCodeFixture.Agent(client, directory, hooks: null, id: "helper");
        await using var lead = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.Tools = [helper.AsAIFunction()]);

        var response = await lead.RunAsync(Script.Of([new Step("helper", new { query = Script.Of([Script.Write("by-helper.txt")]) })]));

        await Assert.That(OpenCodeFixture.Results(response)).Contains("done");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "by-helper.txt")).IsEqualTo("written");
    }

    private static async Task<IReadOnlyList<WorkflowEvent>> WatchAsync(StreamingRun run, Func<WorkflowEvent, Task<bool>>? isLast = null)
    {
        var events = new List<WorkflowEvent>();
        await foreach (var happened in run.WatchStreamAsync(CancellationToken.None))
        {
            events.Add(happened);
            if (isLast is not null && await isLast(happened)) { break; }
        }

        return events;
    }

    private static Workflow Loop(OpenCodeAgent agent, string directory)
    {
        ExecutorBinding write = agent;
        var check = new Check(directory, write.Id, passed: null);
        return new WorkflowBuilder(write).AddEdge(write, check).AddEdge(check, write).Build();
    }

    /// <summary>The .NET step between two agents. It sends the work back until the file is right.</summary>
    private sealed class Check(string directory, string failed, string? passed) : ChatProtocolExecutor("check", new ChatProtocolExecutorOptions { AutoSendTurnToken = false })
    {
        public const string Again = "THE FILE IS WRONG";

        protected override async ValueTask TakeTurnAsync(List<ChatMessage> messages, IWorkflowContext context, bool? emitEvents, CancellationToken cancellationToken = default)
        {
            var isRight = await OpenCodeFixture.ReadAsync(directory, "file.txt") == "right";
            if ((isRight ? passed : failed) is not { } next) { return; }
            var text = isRight ? Script.Of([Script.Read("file.txt")]) : $"{Again} {Script.Of([Script.Write("file.txt", "right")])}";
            await context.SendMessageAsync(new List<ChatMessage> { new(ChatRole.User, text) }, next, cancellationToken);
            await context.SendMessageAsync(new TurnToken(emitEvents), next, cancellationToken);
        }
    }
}
