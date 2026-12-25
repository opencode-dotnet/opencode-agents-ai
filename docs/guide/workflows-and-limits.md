# Workflows and limits

Date: 2026-12-25

`OpenCodeAgent` is an `AIAgent`, so Agent Framework's workflows, agent middleware and `UseOpenTelemetry` accept it like any other agent. OpenCode runs the
tools and keeps the conversation history. That is why some features behave differently.

## Use the agent in a workflow

An OpenCode agent can be a step of a workflow, next to other agents and plain .NET code. Each agent keeps its session for the whole workflow, so a loop that returns
to an agent continues the same conversation.

The [workflow playground](https://github.com/opencode-dotnet/opencode-agents-ai/tree/master/playground/workflow) is a complete app: two OpenCode agents and a test step
fix a bug, with a loop, permissions and a typed answer.

Agent Framework passes chat messages from an agent to the next step. **A plain function that takes a `string` does not receive them,** and the workflow then ends after the
agent, without an error. Derive the step from Agent Framework's `ChatProtocolExecutor` instead:

```csharp
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

internal sealed class TestStep() : ChatProtocolExecutor("Test")
{
    protected override async ValueTask TakeTurnAsync(List<ChatMessage> messages, IWorkflowContext context, bool? emitEvents, CancellationToken cancellationToken = default)
    {
        // The next agent gets only what this step sends.
        var output = await RunTestsAsync(cancellationToken);
        await context.SendMessageAsync(new List<ChatMessage> { new(ChatRole.User, output) }, cancellationToken: cancellationToken);
    }
}
```

- **A function step has to return a `ValueTask`.** One that returns a `Task` compiles, but the workflow ends after it, also without an error.
- **If two agents follow each other directly,** the second one gets the task and the first one's answer as one text, without the names of the speakers.
- **Set `id` when you create an agent for a workflow with checkpoints.** Agent Framework names the step after the agent, and an agent without an ID gets a new one each time
  your app starts.
- **Going back to a checkpoint** restores the session's ID. It does not undo the conversation in OpenCode or the changes to files.

## Run options

Of `AgentRunOptions`, the agent only uses `ResponseFormat`. This has three consequences:

- **An OpenCode agent cannot hand off to another agent.** Agent Framework passes its handoff functions in the run options. Another agent can hand off to an OpenCode
  agent. To let an OpenCode agent use another agent, pass that agent as a function, with `AsAIFunction()` in `tools`.
- **There are no background responses.** With `AllowBackgroundResponses`, a run still returns the complete answer. The agent never returns a `ContinuationToken` and rejects one
  that you pass.
- **A workflow does not pass a response format to its agents.** Add it with agent middleware if a step should return a [typed answer](typed-answers.md).

## Other differences

- **System messages are sent as user text,** together with the text of all other messages. Put text that the model must trust into `instructions`.
- **Function middleware does not work,** because OpenCode runs the tool loop. Agent middleware works.
- **If a model replaces its streamed text at the end,** the answer keeps the streamed text. OpenCode's final text is in the event
  `session.text.ended` or `session.reasoning.ended`, which is the `RawRepresentation` of the content in that update.
