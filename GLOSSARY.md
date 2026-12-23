# OpenCode Agents AI

Shared vocabulary for the OpenCode MAF provider. These terms distinguish its MAF boundary, the
upstream OpenCode domain and the .NET toolchain.

## Language

### SDKs and participants

**OpenCode .NET SDK**:
The typed .NET client library for the OpenCode API used by SDK-backed adapter capabilities.
_Avoid_: SDK (when ambiguous), .NET SDK (when referring to the OpenCode client library)

**.NET SDK**:
The .NET development and tool-acquisition toolchain, distinct from the OpenCode .NET SDK client library.
_Avoid_: OpenCode .NET SDK (when referring to the toolchain), .NET runtime (when referring to the SDK toolchain)

**Microsoft Agent Framework (MAF)**:
The orchestration runtime for agents and workflows.
_Avoid_: the framework (when referring to this product)

**Provider**:
This package: it makes OpenCode available to MAF as an `AIAgent`.
_Avoid_: provider (when referring to a service that runs models; say model provider)

**Reference provider**:
Microsoft's MAF provider for Copilot, `Microsoft.Agents.AI.Copilot`, whose features this package offers for OpenCode.
_Avoid_: template, upstream (upstream is OpenCode)

**Agent**:
An MAF `AIAgent`.
_Avoid_: agent (when referring to an OpenCode subagent or an OpenCode agent profile)

**OpenCode agent**:
This product's `AIAgent` over OpenCode sessions.
_Avoid_: agent (when referring to an OpenCode subagent or an OpenCode agent profile)

**Agent profile**:
A named persona configured in OpenCode, such as `build`, that an OpenCode session uses. The OpenCode
.NET SDK calls it an Agent.
_Avoid_: agent (when ambiguous), OpenCode agent (which is this product's `AIAgent`)

**Agent session**:
An MAF `AgentSession` holding the reference to an OpenCode session.
_Avoid_: session (when ambiguous), OpenCode session (when referring to the MAF session)

**OpenCode session**:
The server-side conversation that an agent session refers to.
_Avoid_: session (when ambiguous), agent session (when referring to the OpenCode conversation)

**Harness**:
The runtime that turns a model into an agent; OpenCode is the harness, and MAF's `HarnessAgent` is a peer harness, not a host.
_Avoid_: host (when referring to `HarnessAgent` as a container for OpenCode)

**Run**:
One `RunAsync` call.
_Avoid_: run (when ambiguous), workflow run (when referring to one agent call)

**Workflow run**:
An MAF workflow execution.
_Avoid_: run (when ambiguous), agent run (when referring to a workflow execution)

**Turn**:
Everything an OpenCode session does from one idle point to the next, prompts that join it while it is
busy included. A server shutdown does not close a turn, because the resumed session continues it. One
run can span several turns: a background job's notice starts another one
([run boundary](docs/architecture/agent-integration.md#a-run)).
_Avoid_: execution, run (when referring to the OpenCode side)

**Background job**:
A subagent or shell that OpenCode runs beside a turn and that can outlive it. When the job ends, OpenCode
puts a notice in the session's inbox, and the agent answers it in a new turn.
_Avoid_: background task, background work (when one job is meant)

**Application tool**:
A function of the consuming application that the model may call during a turn; in MAF, an `AIFunction`.
_Avoid_: tool (when ambiguous; OpenCode has tools of its own), MCP tool

**Instructions**:
Text from the consuming application that is added to OpenCode's own system prompt.
_Avoid_: prompt (the input of one turn), system prompt (OpenCode owns it)

**Message attachment**:
Content beside a message's text that reaches the model with the prompt; in MAF, a `DataContent`.
_Avoid_: attachment (when ambiguous; the OpenCode .NET SDK uses it for a terminal connection)

**Permission request**:
A question that OpenCode raises during a turn about whether an action may proceed; the caller answers it.
_Avoid_: approval, tool approval (MAF's approval content, which this product does not use)

**Form**:
A structured question that OpenCode raises for the user, answered or cancelled by a client.
_Avoid_: permission request (which asks whether an action may proceed)

**Response update**:
An MAF `AgentResponseUpdate`.
_Avoid_: event (when ambiguous), OpenCode event (when referring to a response update)

**OpenCode event**:
A server-sent event of the OpenCode server.
_Avoid_: event (when ambiguous), response update (when referring to an OpenCode event)

**Workflow**:
An MAF workflow that orchestrates executors.
_Avoid_: workflow (when referring only to one agent's run)

**Executor**:
An execution node in an MAF workflow.
_Avoid_: agent (when the executor is not an `AIAgent`)

**Checkpoint**:
Persisted MAF workflow state used to restore a workflow execution.
_Avoid_: OpenCode session (when referring to a workflow checkpoint)

**OpenCode server process**:
A running `opencode serve` process, which can serve many directories and clients at once.
_Avoid_: server (when ambiguous)
