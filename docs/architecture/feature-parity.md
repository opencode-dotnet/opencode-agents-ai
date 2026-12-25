# Feature Parity

Date: 2026-12-23

The definition of done for this package (`../VISION.md`): what Microsoft's Copilot provider
(`Microsoft.Agents.AI.Copilot`, MAF 1.29.0) offers, and the proof that this package offers the
same for OpenCode. This file owns the state of each feature; the roadmap only links here.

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
| 13 | `AsAIAgent` on the client, both overloads | Proven | The parameters and their order are the same, except the type of a tool (row 10); `options` is required, so that a call without arguments is not ambiguous. `AsAIAgent_Should_Set_The_Instructions_In_Every_Run`, `AsAIAgent_Should_Use_The_Options` |
| 14 | The session's configuration, for a new and for a continued session: model, working directory, tools, MCP servers, skills, custom agents and hooks | Proven | The hooks are OpenCode's, not Copilot's: before and after a tool, for a permission, before a prompt, for what the model reads in a step, before each request to a model and after one that failed, before each step, and before the agent stops. A continued session stays in its directory when the option names the same project. `OpenCodeAgentConfigurationTests`, `SessionRulesTests`, `RunAsync_Should_Create_A_Session_With_The_Options_When_The_Session_Has_No_Id`; real server 2026-12-22: model, agent and an MCP tool in a new and a continued session, with and without Code Mode, after a restart, and with a server that cannot start; permission rules and the directory of a continued session, in a worktree, in another repository, outside one, and while the session is busy; the hooks: `HookCallbacksTests`, `HookConnectionTests`, `BridgeSetupTests`; [skills and custom agents](agent-integration.md#the-applications-skills-and-agents): `BridgeSkillTests`, `BridgeAgentTests`, `BridgeAdditionsTests`; hooks, skills, agents and MCP servers of one session on a real server: the [server tests](../engineering/quality-gates.md) |
| 15 | The application's own model endpoint and key, also a token that changes, in [the shape of OpenCode's configuration](agent-integration.md#the-applications-own-model-endpoint) | Proven | `BridgeProviderTests`, `HookCallbacksTests`; on a real server the [server tests](../engineering/quality-gates.md) |
| 16 | A callback for the agent's questions to the user | Proven | `FormResponderTests`; real server 2026-12-22: a question of the agent and of a subagent, an MCP server's form and link, in a script and in a subagent, nobody answers, a refused answer, and a second run in the directory that is not asked |
| 17 | An `ILoggerFactory` parameter | Proven | `RunAsync_Should_Complete_The_Sessions_Rules`, `RunAsync_Should_Warn_And_Go_On_When_An_Mcp_Server_Is_Not_Usable` |
| 18 | `AgentRunOptions` are ignored, except `ResponseFormat` | Proven | Microsoft's provider ignores that one too, so its `RunAsync<T>` depends on what the model writes. Here [the answer has the form](agent-integration.md#an-answer-in-a-form): `AnswerSchemaTests`, `StructuredAnswerTests`; on a real server the [server tests](../engineering/quality-gates.md). `RunAsync_Should_Queue_The_Messages_Text_Whatever_The_Run_Options_Say`. A `ContinuationToken` is refused, where Microsoft's provider ignores it: `RunAsync_Should_Refuse_A_Continuation_Token` |
| 19 | The package brings the vendor's command-line program into the build output | Dropped 2026-12-22: it belongs to Copilot's SDK | Copilot's SDK downloads its program during the build, and Microsoft's package passes that on to a project that references only itself. An OpenCode server often runs already or on another machine, the program has 274 MB, and the user keeps their own `opencode` up to date. The README says how to install it, and the OpenCode SDK says so when it does not find it |
| 20 | Two short samples: a permission prompt, and an own model endpoint and key | Proven | `playground/OpenCode.Agents.AI.Playground.PermissionPrompt`; real server 2026-12-22: approved and declined. `playground/OpenCode.Agents.AI.Playground.OwnEndpoint`; real server 2026-12-23, with an endpoint on the same machine. What they show has its own tests: `PermissionResponderTests`, `BridgeProviderTests` |
| 21 | A `JsonSerializerOptions` parameter | Dropped 2026-12-22: it would do nothing here | Microsoft's provider uses it only to read a tool call's arguments into a dictionary. The OpenCode SDK already has them as a dictionary, and a function's result follows the function's own options |

How OpenCode meets a row is in `agent-integration.md`: when a turn ends, what happens without a
permission callback, and what a cancelled run does on the server.

MAF's workflows, checkpoints and agent middleware take any `AIAgent`, so they need no row. The proof of
runs, sessions and `tools` includes one inside a MAF workflow. Two parts of MAF are made for agents over an
`IChatClient`, and neither this package nor Microsoft's provider has them:

- In a handoff workflow another agent can hand off to an OpenCode agent, but an OpenCode agent cannot hand
  off. MAF gives the handoff functions and their instructions in the run options, which both providers
  ignore (row 18). Real server 2026-12-22: a handoff to an OpenCode agent worked, one from it did not, and a
  group chat with turns in a fixed order worked.
- Function middleware refuses an agent without MAF's own tool loop. OpenCode runs the tool loop here, as
  Copilot does there. Real server 2026-12-22: function middleware refused, and agent middleware worked for
  both kinds of run.

Microsoft's provider passes on more hooks than row 14 names: `OnUserPromptTransformed`, `OnAgentStop`,
`OnSubagentStart` and `OnSubagentStop`. They are Copilot's. OpenCode's own hooks are the measure here.

Web links and hosted files as attachments have no row, because `DataContent` is the only attachment that
Microsoft's provider sends, and it leaves the others out without an error. This package fails the run instead.

## Rules

- The abstractions come from MAF, and the list of capabilities comes from Microsoft's provider. The shape of
  what the harness owns, such as hooks, agent profiles, skills and model providers, is OpenCode's: its names
  and its meaning, not Copilot's translated.
- The state is `Proven`, `Partly` with what is missing, `Planned`, or `Dropped` with the date and the
  reason. Only the maintainer drops a row, because OpenCode cannot support it, and the reason links
  the checks (`../engineering/workflow.md`, Claims about OpenCode). A row without a state is a defect.
- `Proven` names its proof: the test that fails when the feature breaks, and the date of a run against
  a real OpenCode server for each row that depends on what the server or the model does.
- The change that adds or breaks a feature updates its row.
- `CanonTests` fails when a row has no state, when a proof names a test that does not exist, and when
  the MAF version above is not the one that the package uses.
- When the MAF version moves, compare Microsoft's provider again and update the rows first.
