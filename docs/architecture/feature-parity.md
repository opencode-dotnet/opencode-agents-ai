# Feature Parity

Date: 2027-01-02

The definition of done for this package (`../VISION.md`), in two lists. The first one is the floor: what
Microsoft's Copilot provider (`Microsoft.Agents.AI.Copilot`, MAF 1.29.0) offers, and the proof that this
package offers the same for OpenCode. The second one is what a user of MAF expects of an agent beside
that. This file owns the state of each feature; the roadmap only links here.

## What Microsoft's provider offers

| # | Feature of Microsoft's provider | State | Proof |
|---|---|---|---|
| 1 | An `AIAgent` over the client that the application passes in, with client ownership, ID, name and description | Proven | `OpenCodeAgentTests`; real server 2026-12-22 |
| 2 | Run and streaming run | Proven | `OpenCodeAgentRunTests`; real server 2026-12-22 |
| 3 | A run that the caller cancels or stops reading ends early and releases what it holds | Proven | `RunAsync_Should_Interrupt_From_Each_Background_Cancellation_Point`, `RunStreamingAsync_Should_Stop_The_Turn_When_The_Caller_Stops_Reading`, `RunCancellationTests`; real server 2026-12-22: cancelled while queued, during a turn, a tool, a permission request and a background job |
| 4 | Sessions: create, continue by ID, read the ID, serialize and restore, MAF's `StateBag` included | Proven | `OpenCodeAgentSessionTests`, `RunAsync_Should_Continue_The_Session_When_It_Has_An_Id`; real server 2026-12-22: a new and a continued session |
| 5 | Text, tool calls, tool results, failed ones included, and usage (cache, reasoning and cost included) as MAF content; every event keeps its original as `RawRepresentation` | Proven | `TurnEventMapperTests`, `RunStreamingAsync_Should_Carry_Unknown_Events_As_Raw_Representation`; real server 2026-12-22. Beyond Microsoft's provider: a tool's images and files (`Map_And_Reconcile_Should_Give_The_Files_Of_A_Tool_Beside_Its_Text`) and a `FinishReason` |
| 6 | A failure during the run reaches the caller as an exception | Proven | `RunAsync_Should_Preserve_The_Original_Turns_Outcome_While_Settling`, `TurnOutcomeTests`; real server 2026-12-22: a model that does not exist, and a session that stopped before the prompt |
| 7 | The run ends by itself when the agent has finished | Proven | `OpenCodeAgentRunEndTests`, `BackgroundJobsTests`; real server 2026-12-22: with and without background jobs |
| 8 | The application's permission callback answers what the agent asks to do | Proven | `PermissionResponderTests`; real server 2026-12-22: approved, rejected, and asked by a subagent |
| 9 | Message attachments: `DataContent` goes with the prompt; a temporary file made for it is private and removed after the run | Proven | `OpenCodeAgentAttachmentTests`; real server 2026-12-22. OpenCode accepts the bytes with the prompt, so no temporary file exists |
| 10 | `tools`: the application's own functions | Proven | `AIFunction` instead of `AIFunctionDeclaration`: OpenCode needs the function's code. `OpenCodeAgentToolTests`; real server 2026-12-22: a new and a continued session, a cancelled run, another session in the directory, and inside a MAF workflow |
| 11 | `ApprovalRequiredAIFunction`: such a tool asks through the permission callback; a rule that the application set itself wins, with a warning in the log | Proven | `RunAsync_Should_Complete_The_Sessions_Rules`; real server 2026-12-22: approved and rejected |
| 12 | `instructions` added to the system prompt | Proven | `AsAIAgent_Should_Set_The_Instructions_In_Every_Run`; real server 2026-12-22 |
| 13 | `AsAIAgent` on the client, both overloads | Proven | The parameters and their order are the same, except the type of a tool (row 10), and a `loggerFactory` at the end, as for other agents of the framework; `options` is required, so that a call without arguments is not ambiguous. `AsAIAgent_Should_Set_The_Instructions_In_Every_Run`, `AsAIAgent_Should_Use_The_Options` |
| 14 | The session's configuration, for a new and for a continued session: model, working directory, tools, MCP servers, skills, custom agents and hooks | Proven | The hooks are OpenCode's, not Copilot's: before and after a tool, for a permission, before a prompt, for what the model reads in a step, before each request to a model and after one that failed, before each step, and before the agent stops. A continued session stays in its directory when the option names the same project. `OpenCodeAgentConfigurationTests`, `SessionRulesTests`, `RunAsync_Should_Create_A_Session_With_The_Options_When_The_Session_Has_No_Id`; real server 2026-12-22: model, agent and an MCP tool in a new and a continued session, with and without Code Mode, after a restart, and with a server that cannot start; permission rules and the directory of a continued session, in a worktree, in another repository, outside one, and while the session is busy; the hooks: `HookCallbacksTests`, `HookConnectionTests`, `BridgeSetupTests`; [skills and custom agents](agent-integration.md#the-applications-skills-and-agents): `BridgeSkillTests`, `BridgeAgentTests`, `BridgeAdditionsTests`; hooks, skills, agents and MCP servers of one session on a real server: the [server tests](../engineering/quality-gates.md) |
| 15 | The application's own model endpoint and key, also a token that changes, in [the shape of OpenCode's configuration](agent-integration.md#the-applications-own-model-endpoint) | Proven | `BridgeProviderTests`, `HookCallbacksTests`; on a real server the [server tests](../engineering/quality-gates.md) |
| 16 | A callback for the agent's questions to the user | Proven | `FormResponderTests`; real server 2026-12-22: a question of the agent and of a subagent, an MCP server's form and link, in a script and in a subagent, nobody answers, a refused answer, and a second run in the directory that is not asked |
| 17 | An `ILoggerFactory` parameter | Proven | `RunAsync_Should_Complete_The_Sessions_Rules`, `RunAsync_Should_Warn_And_Go_On_When_An_Mcp_Server_Is_Not_Usable` |
| 18 | `AgentRunOptions` are ignored | Proven | Here some of them count (row G), and the log names the others. Microsoft's provider ignores `ResponseFormat` too, so its `RunAsync<T>` depends on what the model writes. Here [the answer has the form](agent-integration.md#an-answer-in-a-form): `AnswerSchemaTests`, `StructuredAnswerTests`; on a real server the [server tests](../engineering/quality-gates.md). `RunAsync_Should_Queue_The_Messages_Text_Whatever_The_Run_Options_Say`. A `ContinuationToken` of another agent is refused, where Microsoft's provider ignores it: `RunAsync_Should_Refuse_Options_That_Lead_Somewhere_Else` |
| 19 | The package brings the vendor's command-line program into the build output | Dropped 2026-12-22: it belongs to Copilot's SDK | Copilot's SDK downloads its program during the build, and Microsoft's package passes that on to a project that references only itself. An OpenCode server often runs already or on another machine, the program has 274 MB, and the user keeps their own `opencode` up to date. The README says how to install it, and the OpenCode SDK says so when it does not find it |
| 20 | Two short samples: a permission prompt, and an own model endpoint and key | Proven | `playground/permission-prompt`; real server 2026-12-22: approved and declined. `playground/own-endpoint`; real server 2026-12-23, with an endpoint on the same machine. What they show has its own tests: `PermissionResponderTests`, `BridgeProviderTests` |
| 21 | A `JsonSerializerOptions` parameter | Dropped 2026-12-22: it would do nothing here | Microsoft's provider uses it only to read a tool call's arguments into a dictionary. The OpenCode SDK already has them as a dictionary, and a function's result follows the function's own options |

How OpenCode meets a row is in `agent-integration.md`: when a turn ends, what happens without a
permission callback, and what a cancelled run does on the server.

Microsoft's provider passes on more hooks than row 14 names: `OnUserPromptTransformed`, `OnAgentStop`,
`OnSubagentStart` and `OnSubagentStop`. They are Copilot's. OpenCode's own hooks are the measure here.

Web links and hosted files as attachments have no row, because `DataContent` is the only attachment that
Microsoft's provider sends, and it leaves the others out without an error. This package fails the run instead.

## What a user of the framework expects

The agent itself is in the first list. This one has what an application builds with it. Tries without a real model used a scripted one.

| | Expectation | State | Proof, or what happens instead |
|---|---|---|---|
| A | A step of a workflow, beside other agents and .NET code | Works | `WorkflowServerTests`: streaming, and a loop back to an agent in the same session. Real server 2026-12-25, also with a real model: tool calls, and a permission question during a step. [What a .NET step between two agents needs](../guide/workflows-and-limits.md#use-the-agent-in-a-workflow) |
| B | Checkpoints of a workflow | Works in another way | The checkpoint has the session's ID and `StateBag`, and a workflow goes on from it with new objects of the application (`WorkflowServerTests`, `OpenCodeAgentSessionTests`). It does not take back the conversation in OpenCode or the files |
| C | Another agent hands off to this one | Works | Real server 2026-12-22 |
| D | This agent hands off to another one | Works | `RunOptionsServerTests`: to another OpenCode agent and back, with and without Code Mode. Real server 2026-12-26, also with a real model |
| E | Group chat | Works in another way | Real server 2026-12-22, with turns in a fixed order. The agent gets the messages of the others as one text, [with the names](agent-integration.md#what-the-prompt-contains) (`PromptTextTests`) |
| F | An answer as an object, `RunAsync<T>` | Works | `AnswerSchemaTests`, `StructuredAnswerTests`. A workflow passes no run options to its agents, so there it takes agent middleware that adds the format (`WorkflowServerTests`) |
| G | Functions, instructions and settings for one run | Works in another way | `RunOptionsServerTests`: functions, also ones that only the caller can run, and instructions. The model and its settings do not change (`RunAsync_Should_Warn_Once_About_Each_Option_Without_An_Effect`) |
| H | A long answer in the background, with a continuation token | Works in another way | `BackgroundServerTests`: fetched by another application, with a question that waited. `CrashServerTests`: after a restart of the server. Not for a stream, and not for an agent with [something that lives in the application](agent-integration.md#an-answer-that-is-fetched-later) |
| I | Approvals as MAF's own content, which a workflow and a user interface can show | Does not work | A callback answers while the run waits ([ADR 0002](../adr/0002-permission-requests-go-to-a-caller-callback.md)) |
| J | Two runs in one session at the same time | Does not work | They would [share the functions, instructions and callbacks](agent-integration.md#one-run-at-a-time-in-a-session), so the second one is refused. Runs of two clients or two processes do not notice each other |
| K | Agent middleware | Works | Real server 2026-12-22, for both kinds of run |
| L | Function middleware | Does not work | MAF refuses an agent without its own tool loop. Real server 2026-12-22. [Hooks](../guide/permissions-and-hooks.md) take its place |
| M | Middleware around the model's client | Does not work | OpenCode calls the model. `OnSessionModelRequest` and `OnSessionContext` see each request |
| N | Conversation history and compaction by MAF | Works in another way | OpenCode keeps and compacts the conversation |
| O | Roles and authors of the messages | Works in another way | All text becomes one prompt, and what another author said begins with the name. `Instructions` go into the system prompt |
| P | Telemetry with `UseOpenTelemetry` | Works | `OpenCodeAgentTelemetryTests`, `WorkflowServerTests`: one trace for a workflow, and for each agent a span with session, model and cost |
| Q | `GetService` | Works in another way | It gives the agent and its metadata (`GetService_Should_Return_Provider_Metadata_Named_Opencode`), not the `OpenCodeClient` |
| R | This agent as a function of another one, and the other way round, with `AsAIFunction` | Works | `WorkflowServerTests`: called by another OpenCode agent. Real server 2026-12-25: also by the application |
| S | Context providers with `UseAIContextProviders` | Works in another way | Tried 2027-01-02 on OpenCode 2.6.7 with `Microsoft.Agents.AI` 1.29.0, in a run and in a stream. The provider sees the whole answer with its tool calls, and its state is stored with the session. What it adds becomes part of the prompt, so it stays in the conversation in OpenCode, once for each run |
| T | Dependency injection and MAF's hosting | Works | Tried 2027-01-02 on OpenCode 2.6.7 with `Microsoft.Agents.AI.Hosting` 1.29.0-preview.261207.1: `AddAIAgent`, and a session store that goes on with the conversation. Of two requests at once in one stored conversation, the second one is refused (row J), and the next one works |
| U | Evaluation with `EvaluateAsync` | Works | Tried 2027-01-02 on OpenCode 2.6.7 with `Microsoft.Agents.AI` 1.29.0 and its `LocalEvaluator`: checks of the text, of the tool calls by the names of the application, and of their arguments. Not tried with a model as the judge |
| V | Declarative agents and workflows | Does not work | MAF needs a factory for each kind of agent, and this package has none |
| W | One agent for many users at the same time | Works | `SessionServerTests`: functions and permission requests reach their own user. In one directory, the bridge hides the functions of the others (`McpServerTests`) |
| X | The agent as an A2A server | Works in another way | Tried 2027-01-02 on OpenCode 2.6.7 with `Microsoft.Agents.AI.Hosting.A2A.AspNetCore` 1.29.0-preview.261207.1 and the framework's own client: an answer, a conversation that goes on, and an error. The package returns each answer as one message, also to a client that streams or wants to fetch it later. Its mode with tasks is not public |
| Y | The agent behind AG-UI | Works | Tried 2027-01-02 on OpenCode 2.6.7 with `Microsoft.Agents.AI.Hosting.AGUI.AspNetCore` 1.29.0-preview.261207.1: text, tool calls with their results, the end and an error come in the right order. A client sends the whole conversation each time. With a session store the model reads the earlier messages again in each turn, and so it does with an agent of the framework. Without one, each message starts a new session in OpenCode |
| Z | DevUI | Works | Tried 2027-01-02 on OpenCode 2.6.7 with `Microsoft.Agents.AI.DevUI` 1.29.0-preview.261207.1, through the addresses that its page calls: it finds the agent, and an answer comes with its tool calls. With a session store the conversation stays in one session, without one each message starts a new one. The page itself was not used in a browser |

## Rules

- The abstractions come from MAF, and the first list comes from Microsoft's provider. The shape of
  what the harness owns, such as hooks, agent profiles, skills and model providers, is OpenCode's: its names
  and its meaning, not Copilot's translated.
- In the first list, the state is `Proven`, `Partly` with what is missing, `Planned`, or `Dropped` with the date and the
  reason. Only the maintainer drops a row, because OpenCode cannot support it, and the reason links
  the checks (`../engineering/workflow.md`, Claims about OpenCode). A row without a state is a defect.
- In the second list, the state is `Works`, `Works in another way`, `Does not work` or `Not tried`. `Works` names a test
  or the date of a run against a real server; the others say what happens instead. When the package is done, no row says `Not tried`.
- `Proven` names its proof: the test that fails when the feature breaks, and the date of a run against
  a real OpenCode server for each row that depends on what the server or the model does.
- The change that adds or breaks a feature updates its row.
- `CanonTests` fails when a row has no state, when a proof names a test that does not exist, and when
  the MAF version above is not the one that the package uses.
- When the MAF version moves, compare Microsoft's provider again and update the rows first.
