# Feature Parity

Date: 2026-12-22

The definition of done for this package (`../VISION.md`): what Microsoft's GitHub Copilot provider
(`Microsoft.Agents.AI.GitHub.Copilot`, MAF 1.28.0) offers, and the proof that this package offers the
same for OpenCode.

| # | Feature of Microsoft's provider | State | Proof |
|---|---|---|---|
| 1 | An `AIAgent` over the vendor's client, with client ownership, ID, name and description | Planned | |
| 2 | Run and streaming run | Planned | |
| 3 | Sessions: create, continue by ID, serialize, restore | Planned | |
| 4 | Text, tool calls, tool results and usage as MAF content; every other event as raw content | Planned | |
| 5 | A failed session or a lost server ends the run with an error | Planned | |
| 6 | The run ends when the session is idle, with every answer that the prompt led to | Planned | |
| 7 | A permission callback; without one, nothing is approved | Planned | |
| 8 | Attachments: `DataContent` in a message reaches the model | Planned | |
| 9 | `tools`: the application's own functions | Planned | |
| 10 | `ApprovalRequiredAIFunction`: such a tool asks first | Planned | |
| 11 | `instructions` added to the system prompt | Planned | |
| 12 | `AsAIAgent` on the client, both overloads | Planned | |
| 13 | The vendor's session configuration | Planned | |
| 14 | A callback for the agent's questions to the user | Planned | |
| 15 | `JsonSerializerOptions` and `ILoggerFactory` parameters | Planned | |
| 16 | `ResponseFormat` is ignored | Planned | |
| 17 | A short sample with a permission prompt | Planned | |

MAF's workflows, checkpoints and middleware work with any `AIAgent`, so they need no row. Rows 2, 3
and 9 are proven inside a MAF workflow as well.

## Rules

- The state is `Proven`, `Partly` with what is missing, `Planned`, or `Dropped` with the date and the
  reason. Only the maintainer drops a row. A row without a state is a defect.
- `Proven` names its proof: the test that fails when the feature breaks, and the date of a run against
  a real OpenCode server for each row that depends on what the server or the model does.
- The change that adds or breaks a feature updates its row.
- When the MAF version moves, compare Microsoft's provider again and update the rows first.
