using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>The scenario: an OpenCode agent writes, .NET code tests, and a second agent reviews. The rest of this project shows it.</summary>
internal static class BugWorkflow
{
    public static Microsoft.Agents.AI.Workflows.Workflow Build(OpenCodeClient client, string folder, Action<OpenCodeAgentOptions> useModel, Func<PermissionRequest, CancellationToken, ValueTask<SessionPermissionReplyRequest>> ask)
    {
        // May change the code after a question. It cannot see the tests, so it learns their rules only when they fail.
        var writer = Agent("Write", "You repair the code of a small shop. You cannot see the tests in ShopTests.cs; the next step runs them and tells you what fails. End with one sentence about what you changed.",
            [Rule("read", PermissionEffect.Allow), Rule("glob", PermissionEffect.Allow), Rule("edit", PermissionEffect.Ask), Rule("read", PermissionEffect.Deny, "*ShopTests.cs"), Rule("edit", PermissionEffect.Deny, "*ShopTests.cs")]);
        // May read everything and change nothing.
        var reviewer = Agent("Review", "You review a repair in the code of a small shop. Read the code and the tests. Give at most three short remarks.",
            [Rule("read", PermissionEffect.Allow), Rule("glob", PermissionEffect.Allow), Rule("grep", PermissionEffect.Allow)]);

        ExecutorBinding write = writer.UseOpenTelemetry().Build();
        // A workflow gives its agents no run options, so this adds the form of the answer.
        ExecutorBinding review = reviewer.UseOpenTelemetry().Use((messages, session, _, next, token) => next(messages, session, new AgentRunOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema<Review>() }, token)).Build();
        var test = new TestStep(folder, failed: write.Id, passed: review.Id);
        return new WorkflowBuilder(write).AddEdge(write, test).AddEdge(test, write).AddEdge(test, review)
            // Only the steps and the agents in the trace, not each message between them.
            .WithOpenTelemetry(trace => (trace.DisableMessageSend, trace.DisableEdgeGroupProcess) = (true, true))
            .Build();

        AIAgentBuilder Agent(string name, string instructions, PermissionRule[] allowed)
        {
            // The last rule that matches decides, so everything is forbidden that is not named after the first one.
            var options = new OpenCodeAgentOptions { Directory = folder, Instructions = instructions, Permissions = [Rule("*", PermissionEffect.Deny), .. allowed], OnPermissionRequest = ask };
            useModel(options);
            return client.AsAIAgent(options, id: name, name: name).AsBuilder();
        }
    }

    private static PermissionRule Rule(string action, PermissionEffect effect, string resource = "*") => new() { Action = action, Resource = resource, Effect = effect };
}
