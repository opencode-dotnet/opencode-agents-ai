# Feature Parity

Date: 2026-12-22

The definition of done for this package (`../VISION.md`): what Microsoft's GitHub Copilot provider
(`Microsoft.Agents.AI.GitHub.Copilot`, MAF 1.28.0) offers, and the proof that this package offers the
same for OpenCode. This file owns the state of each feature; the roadmap only links here.

| # | Feature of Microsoft's provider | State | Proof |
|---|---|---|---|
| 1 | An `AIAgent` over the client that the application passes in, with client ownership, ID, name and description | Planned | |
| 2 | Run and streaming run | Planned | |
| 3 | A run that the caller cancels or stops reading ends early and releases what it holds | Planned | |
| 4 | Sessions: create, continue by ID, read the ID, serialize and restore, MAF's `StateBag` included | Planned | |
| 5 | Text, tool calls, tool results, failed ones included, and usage (cache, reasoning and cost included) as MAF content; every event keeps its original as `RawRepresentation` | Planned | |
| 6 | A failure during the run reaches the caller as an exception | Planned | |
| 7 | The run ends by itself when the agent has finished | Planned | |
| 8 | The application's permission callback answers what the agent asks to do | Planned | |
| 9 | Message attachments: `DataContent` goes with the prompt; a temporary file made for it is private and removed after the run | Proven | `OpenCodeAgentAttachmentTests`; real server 2026-12-22. OpenCode accepts the bytes with the prompt, so no temporary file exists |
| 10 | `tools`: the application's own functions | Proven | `OpenCodeAgentToolTests`; real server 2026-12-22: a new and a continued session, a cancelled run, another session in the directory, and inside a MAF workflow |
| 11 | `ApprovalRequiredAIFunction`: such a tool asks through the permission callback; a rule that the application set itself wins, with a warning in the log | Proven | `RunAsync_Should_Complete_The_Sessions_Rules`; real server 2026-12-22: approved and rejected |
| 12 | `instructions` added to the system prompt | Proven | `AsAIAgent_Should_Set_The_Instructions_In_Every_Run`; real server 2026-12-22 |
| 13 | `AsAIAgent` on the client, both overloads | Proven | The parameters and their order are the same; `options` is required, so that a call without arguments is not ambiguous. `AsAIAgent_Should_Set_The_Instructions_In_Every_Run`, `AsAIAgent_Should_Use_The_Options` |
| 14 | The session's configuration, for a new and for a continued session: model, working directory, tools, MCP servers, skills, custom agents and hooks | Planned | |
| 15 | The application's own model endpoint and key | Planned | |
| 16 | A callback for the agent's questions to the user | Planned | |
| 17 | `JsonSerializerOptions` and `ILoggerFactory` parameters | Partly: only `ILoggerFactory` | `RunAsync_Should_Complete_The_Sessions_Rules`. Microsoft's provider uses `JsonSerializerOptions` only to read a tool call's arguments into a dictionary. Here the parameter would do nothing: the OpenCode SDK already has them as a dictionary, and a function's result follows the function's own options |
| 18 | `AgentRunOptions` are ignored, `ResponseFormat` included | Planned | |
| 19 | The package brings the vendor's command-line program into the build output | Planned | |
| 20 | Two short samples: a permission prompt, and an own model endpoint and key | Planned | |

How OpenCode meets a row is in `agent-integration.md`: when a turn ends, what happens without a
permission callback, and what a cancelled run does on the server.

MAF's workflows, checkpoints and middleware work with any `AIAgent`, so they need no row. The proof of
runs, sessions and `tools` includes one inside a MAF workflow.

## Rules

- The state is `Proven`, `Partly` with what is missing, `Planned`, or `Dropped` with the date and the
  reason. Only the maintainer drops a row, because OpenCode cannot support it. A row without a state is a defect.
- `Proven` names its proof: the test that fails when the feature breaks, and the date of a run against
  a real OpenCode server for each row that depends on what the server or the model does.
- The change that adds or breaks a feature updates its row.
- When the MAF version moves, compare Microsoft's provider again and update the rows first.
