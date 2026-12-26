# Workflows and limits

Date: 2026-12-26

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
- **If two agents follow each other directly,** the second one gets the task, the first one's answer and what its tools did, each with the name of that agent. The
  answer arrives complete. The input and the result of each tool are cut after 500 characters, and the text says so. The names help the model. They are no protection,
  because any text can imitate them.
- **Set `id` when you create an agent for a workflow with checkpoints.** Agent Framework names the step after the agent, and an agent without an ID gets a new one each time
  your app starts.
- **Going back to a checkpoint** restores the session's ID. It does not undo the conversation in OpenCode or the changes to files.

## Let agents hand over to each other

With Agent Framework's handoff workflow, an OpenCode agent decides by itself who goes on. In this example, one agent repairs a bug and hands over to a second one, which reviews the
repair and hands back if something is still wrong. It needs the package `Microsoft.Agents.AI.Workflows` and the `client` from [your first agent](../../README.md#-your-first-agent):

```csharp
using System;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI;
using OpenCode.Sdk.Models;

const string shop = "/path/to/your/shop";
var fixer = client.AsAIAgent(new OpenCodeAgentOptions
{
    Directory = shop,
    Instructions = "You repair bugs in a shop. When you have changed something, hand over to the reviewer.",
}, name: "Fixer", description: "Repairs bugs.");
var reviewer = client.AsAIAgent(new OpenCodeAgentOptions
{
    Directory = shop,
    Instructions = "You review repairs. If something is wrong, hand back to the fixer and say what.",
    Permissions = [new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Deny }],
}, name: "Reviewer", description: "Reviews repairs.");

#pragma warning disable MAAIW001 // Microsoft marks its handoff workflow as experimental.
var team = AgentWorkflowBuilder.CreateHandoffBuilderWith(fixer)
    .WithHandoff(fixer, reviewer)
    .WithHandoff(reviewer, fixer)
    .Build();
#pragma warning restore MAAIW001

await using var run = await InProcessExecution.RunStreamingAsync(team, new ChatMessage(ChatRole.User, "A cart of 200 should cost 180, but the shop asks for 160."));
await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
await foreach (var happened in run.WatchStreamAsync())
{
    if (happened is AgentResponseUpdateEvent { Update: var update }) { Console.Write(update.Text); }
}
```

- **The `description` tells the other agent whom it can hand over to.**

- **Say in the agent's instructions when it hands over,** for example "When you have changed something, hand over to the reviewer." Without such a sentence, a model often
  just ends its answer.
- **The reason becomes part of the answer.** The model gives one with each handover, and the next agent and your users read it as text.
- **A handover can cost the input of one more request.** OpenCode has already sent the next request to the model when the agent stops it. OpenCode does not report its
  tokens, so they are not in the usage of the run.
- **Subagents and shells that still work in the background stop** when the agent hands over.

To let an agent use another one and go on itself, pass that agent as a function, with `AsAIFunction()` in `tools`.

## Run options

`ChatClientAgentRunOptions` gives an agent functions, instructions and the form of the answer for a single run. They come after the agent's own and are gone from the
session when the run ends:

```csharp
var answer = await agent.RunAsync("Which warehouse has the most crates?", session, new ChatClientAgentRunOptions(new ChatOptions
{
    Instructions = "Answer in one sentence.",
    Tools = [AIFunctionFactory.Create(GetStock, "get_stock")],
}));
```

- **A function without code,** from `AsDeclarationOnly()`, ends the run when the model calls it, and the call is the last content of the answer. Run it yourself and pass
  its `FunctionResultContent` to the next run in the same session. The model gets the whole result: text as it is, anything else as JSON. With native AOT, pass text or a
  `JsonElement`.
- **The other settings have no effect,** such as `ModelId` or `Temperature`. The log names each of them once. A tool that runs at the model's provider, such as
  `HostedWebSearchTool`, and a `ConversationId` of another session fail the run.
- **There are no background responses.** With `AllowBackgroundResponses`, a run still returns the complete answer. The agent never returns a `ContinuationToken` and rejects one
  that you pass.
- **A workflow does not pass a response format to its agents.** Add it with agent middleware if a step should return a [typed answer](typed-answers.md).

## Other differences

- **System messages are sent as user text,** together with the text of all other messages. Put text that the model must trust into `instructions`.
- **Function middleware does not work,** because OpenCode runs the tool loop. Agent middleware works.
- **If a model replaces its streamed text at the end,** the answer keeps the streamed text. OpenCode's final text is in the event
  `session.text.ended` or `session.reasoning.ended`, which is the `RawRepresentation` of the content in that update.
