# OpenCode Agents AI Change Log

This document outlines the changes, updates, and important notes for the OpenCode MAF provider.
Each released version links straight to its GitHub Release tag.

## [Unreleased]

- **A change of behavior:** a second run in a session in which another run of the same client is under way now fails with an `InvalidOperationException`. Before,
  its prompt waited and got its own answer, and it shared the functions, hooks and callbacks of the first run. Wait for the first run, or use another session.
- The rules that allow what `McpServersPerSession`, `Skills` and `Agents` bring go out of the session when the run ends. So OpenCode asks again before it uses
  the user's own server, skill or subagent of the same name. After a crash of the application, in the sessions of subagents, and in forks,
  [they stay](docs/guide/permissions-and-hooks.md#permissions-that-stay-after-a-run).
- `AsAIAgent` takes an `ILoggerFactory`, so an agent that is made this way can log its warnings. An application that was compiled against an older version has to be
  compiled again.

## [0.1.0-preview.2] - 2027-01-02

Agents can hand over to each other, and an application can fetch a long answer later. No public name changed.

- **If you set `AllowBackgroundResponses` already:** `0.1.0-preview.1` ignored it. Now `RunAsync` can return before the answer is
  complete. Read the continuation token, or remove the option.
- **Known problem:** with `McpServersPerSession`, `Skills` or `Agents`, the permission rules that the agent adds for them stay in the session after the run.
  If that session later finds another MCP server, skill or subagent of the same name, OpenCode uses it without asking, even if the user's own rule says `ask`.
  It is the same in `0.1.0-preview.1`. The guide says [what you can do](docs/guide/permissions-and-hooks.md#permissions-that-stay-after-a-run).
- An agent can hand over to another one in Agent Framework's handoff workflow. The reason that the model gives is part of the answer.
- `ChatClientAgentRunOptions` gives a run functions and instructions of its own, and its `ResponseFormat` counts, too. A function
  without code ends the run, and the caller gets the call. The log names the options that have no effect. A tool that runs at
  the model's provider, and a `ConversationId` of another session, fail the run.
- `AllowBackgroundResponses` works in `RunAsync`: the run returns a continuation token as soon as OpenCode has the prompt, and a later run with the token
  fetches the answer, also from another process. A question that comes in between waits for that run. An agent with functions, hooks or
  something else that lives in the application still waits for the whole answer, and the log says why.
- An agent knows who said what: a message with the `AuthorName` of somebody else begins with that name, and the tool calls of that
  agent are part of the prompt. The answers of an `OpenCodeAgent` have its name as `AuthorName`.
- Added the dependency `Microsoft.Agents.AI` 1.29.0. An application that uses one of the framework's workflows has it already. For another one
  on .NET 10 it is about 4 MB more.
- Raised `Microsoft.Extensions.Logging.Abstractions` from 10.0.13 to 11.0.1 on every target. With it, an application on .NET 10 also gets
  `Microsoft.Extensions.DependencyInjection.Abstractions` and `System.Diagnostics.DiagnosticSource` in version 11. All three support .NET 10.
- Raised `System.Diagnostics.DiagnosticSource` from 10.0.13 and `System.Threading.Channels` from 10.0.16 to 11.0.1 on .NET Framework and `netstandard2.0`.

## [0.1.0-preview.1] - 2026-12-26

The first package.

- Added `OpenCodeAgent` for Microsoft Agent Framework workflows, with regular and streaming
  runs, session reuse and resume by ID, a permission callback and tags on the caller's activity.
  A run waits for the background work that its prompt starts and returns the answers that follow it.
  It throws when the session fails, also before it took the prompt, and when the server goes away and
  does not come back. A run that is cancelled, abandoned or failed stops its work on the server.
- A run ends when its work died with the server. After a crash and a restart of a plain `opencode serve`, an interrupted
  turn fails with an `InvalidOperationException`, and a subagent or a shell in the background gives a warning in the log
  beside the answer.
- A run fails on an OpenCode that is older than 2.6.0 and says so.
- `OnFormRequest` answers the agent's questions and other forms, also those of an MCP server. Without it, a
  question is cancelled and the model goes on without an answer, any other form of the session fails the run,
  and an MCP server's form waits for another client. When OpenCode asks whether it may search the web, only that
  search is cancelled, and the log says how to allow it.
- `Hooks` runs the application's code before a tool, after it, and when OpenCode decides a permission. It can change or
  refuse a call, replace a result and decide a permission, also in subagents and scripts. The hooks need a small
  plugin in the server, which this package brings: `AddAgentBridge()` loads it in a server that the application
  starts, and `InstallBridge` in one that runs already.
- `Hooks.OnSessionPrompt` can change or refuse a prompt before OpenCode stores it, also one that the model writes for a subagent.
- `Hooks.OnSessionContext` can change what the model reads in one step: the system prompt, the conversation, the tools and the settings.
- `Hooks.OnSessionRetry` decides whether OpenCode sends a failed request to a model again, and after which time.
- `Hooks.OnSessionIdle` can send the agent back to work before it stops, within the same run. It is experimental, as in OpenCode.
- `Hooks.OnSessionStep` can give the model a message before each step. It is experimental, as in OpenCode.
- `Providers` gives the agent the application's own model endpoint. Its address and key go along with each request of the
  session and never become part of the server. `Hooks.OnSessionModelRequest` can change the address and the headers of
  each request, for a token that changes. Both need the same plugin.
- `Skills` and `Agents` give the agent's sessions the application's own skills and agents, while a run lasts. Other
  sessions in the directory do not get them on their own. Both need the same plugin.
- `RunAsync<T>` returns the answer as an object, and `ResponseFormat` with a JSON schema works in every run. The package checks
  the answer against the schema, the model can correct it, and the run fails when there is none that fits.
- A tool's result is its text, and its images and files are in `AdditionalProperties["Files"]` of the
  `FunctionResultContent`.
- The usage follows Microsoft Agent Framework's counting, and each message has its step's cost. The
  response's `FinishReason` is the one of the last model step.
- A run refuses a `ContinuationToken`, because the agent never gives one.
- Message attachments go with the prompt: `DataContent`, and `UriContent` with a `file:`, `data:` or
  `media:` URI.
- `client.AsAIAgent(...)` creates the agent, with the parameters of Microsoft's Copilot provider,
  except that `options` is required and a tool is an `AIFunction`.
- `tools` gives the model the application's own functions, and `ApprovalRequiredAIFunction` makes
  OpenCode ask the permission callback before one runs. `instructions` go into the system prompt.
  With `tools`, the session's rules deny OpenCode's Code Mode unless the application allows `execute`.
- `OpenCodeAgentOptions.McpServers` makes MCP servers available in the session's directory. `Model`, `Agent`,
  `Permissions` and `Directory` apply in every run, also when it continues a session. A continued session moves
  only to a directory of another project.
- `McpServersPerSession` keeps the servers in `McpServers` to the run's session and its subagents, while a run lasts. It needs the plugin, too.
  OpenCode's sign-in is off for them unless the application sets `OAuth` or `Identity`, because all sessions would share the account.
- The constructors take an `ILoggerFactory`. The log says when a stopped run could not stop its work on the server.
- Built on Microsoft Agent Framework 1.29.0.
- Uses `OpenCodeDotNet.Sdk` 2.2.2, which is built for OpenCode 2.6.7.
- On .NET Framework and .NET Standard, uses `System.Text.Json` and `Microsoft.Bcl.AsyncInterfaces` 11.0.1, because Agent
  Framework 1.29.0 needs version 11 there, and `System.Threading.Channels` 10.0.16.

[0.1.0-preview.2]: https://github.com/opencode-dotnet/opencode-agents-ai/releases/tag/v0.1.0-preview.2
[0.1.0-preview.1]: https://github.com/opencode-dotnet/opencode-agents-ai/releases/tag/v0.1.0-preview.1
