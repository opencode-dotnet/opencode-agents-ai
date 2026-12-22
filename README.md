# OpenCode Agents AI

[![CI](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-agents-ai/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-agents-ai/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-agents-ai/master)

> **Unofficial.** This project is not affiliated with or endorsed by the
> [opencode](https://opencode.ai) team.

Use an [OpenCode](https://github.com/anomalyco/opencode) coding session as a node in your
Microsoft Agent Framework (MAF) workflow. `OpenCodeAgent` derives from MAF's `AIAgent` and
uses the published OpenCode .NET SDK. Your graph decides which agent runs next. OpenCode
manages the conversation history and runs the tools.

## Use the provider from source

`OpenCodeDotNet.Agents.AI` is not published yet. Use the .NET SDK selected by this repository's
`global.json`. For a .NET 10 console app in a folder next to `opencode-agents-ai`, add this
project reference to the app's project file:

```xml
<ItemGroup>
  <ProjectReference Include="../opencode-agents-ai/src/OpenCode.Agents.AI/OpenCode.Agents.AI.csproj" />
</ItemGroup>
```

Connect to a running OpenCode server with a configured model. Replace the example endpoint.
To choose the repository for a new session, set `OpenCodeAgentOptions.Directory` to its path
on the server and pass the options to the agent as shown under **Answer permission requests**.
If you omit `Directory`, the new session uses the server process's working directory.
For a CLI server, put its password in the app's `OPENCODE_PASSWORD` environment variable.
This example gives the agent ownership of the client, so disposing the agent disposes the client.

```csharp
using System;
using System.Threading;
using OpenCode.Agents.AI;
using OpenCode.Sdk;

var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri("http://127.0.0.1:4096"),
    Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD"),
});
await using var agent = new OpenCodeAgent(client, ownsClient: true);
var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var response = await agent.RunAsync("Summarize this repository.", session,
    cancellationToken: deadline.Token);
Console.WriteLine(response.Text);
var savedSessionId = session.SessionId!;
```

### Continue a conversation

Keep a separate session for each conversation. When a loop returns to a role, pass its
`session` and only the new input. Each run combines the input messages' text into one prompt.
With no input text, it sends nothing. Use `RunStreamingAsync` to read updates as they arrive.

The first nonempty run creates the OpenCode session. Save its ID to resume the conversation
later on the same server. For example, after the code above:

```csharp
var resumed = await agent.CreateSessionAsync(savedSessionId);
using var nextDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var followUp = await agent.RunAsync("Which file should I read first?", resumed,
    cancellationToken: nextDeadline.Token);
Console.WriteLine(followUp.Text);
```

### Answer permission requests

Without a callback, the agent rejects permission requests with an explanation. To choose
the reply in your app, add `using OpenCode.Sdk.Models;` and replace the agent construction
above. This callback declines every request it receives. To approve an action once, return
a reply with `Decision = PermissionReply.Once`.

```csharp
var options = new OpenCodeAgentOptions
{
    OnPermissionRequest = (request, token) =>
    {
        token.ThrowIfCancellationRequested();
        return System.Threading.Tasks.ValueTask.FromResult(new SessionPermissionReplyRequest
        {
            Decision = PermissionReply.Reject,
            Message = "This review must not change the workspace.",
        });
    },
};
await using var agent = new OpenCodeAgent(client, options, ownsClient: true);
```

After OpenCode accepts the prompt, the agent lists pending requests for the root session
only. It can miss a child request made before the event subscription started. The callback
handles requests the agent observes for the root and its descendants, at most once per
request ID per run. A child can ask while the agent waits for background work. The agent forwards
your reply unchanged.
If your callback throws, is cancelled or returns no reply, the agent tries once to reject
the request without feedback, even after cancellation. It reports the callback error first
and includes the rejection error if that attempt also fails. With no callback configured,
the agent still rejects with an explanation so OpenCode can continue without the action.

In OpenCode 2.6.6, a rejection also settles pending requests in the same session with the
same source message ID. Two missing IDs match. A request from another message can still
need a reply. If OpenCode reports that the permission request is already gone, the agent
ignores that specific error. Other reply failures surface to the caller.

When a rejection without feedback stops a child, OpenCode tries to notify its parent. The
child can stop before that notification arrives. The agent keeps waiting while the child's
job is listed, even if it is marked cancelled. Delivery can fail or wait for a server restart.

### Set a deadline and plan for reconnects

A busy session queues your prompt, and background work can take long, so give each run a
cancellation token. A network inactivity timeout is not a run deadline.

If the server goes away, the SDK reconnects. After six failed attempts in a row (about 5 to 15
seconds after a drop) the run ends with an `InvalidOperationException`. The turn may still finish
on the server, and you can continue the session when the server is back. If the network fails
without closing the connection, the SDK needs up to 45 seconds to notice.

While you pause iteration or a permission callback waits, the run buffers events without
a fixed limit, including events from other sessions. Keep reading the stream, make callbacks
honor cancellation and dispose the enumerator when you stop. Cancellation cannot force a
paused caller to resume.

After OpenCode acknowledges the prompt, cancellation tries to remove it from the queue.
Once the agent observes delivery, it also tries to interrupt the session and clean up child
sessions and shells. It interrupts child sessions and removes shells for jobs in the session
tree that started at or after prompt admission. A session interrupt can affect another
client's turn. Cleanup can outlast the deadline, and a lost acknowledgement can leave work running.

After a reconnect, the agent reads stored messages without resending the prompt. If you inspect
`RawRepresentation`, the same stored item can appear more than once. An observed terminal stream
error, including overflow, fails the run.

### Get the answer after background work

OpenCode can start a subagent or a shell in the background and answer again when it ends. The run
waits for that work and returns all of these answers. Each answer is a separate message with its
own ID, so `response.Messages[^1].Text` is the last one. The run does not wait for persistent
shells, such as a development server that the agent started, and does not stop them.

### Trace each invocation

Use a distinct `Activity` for each invocation. Sharing one can mix tags from different turns.
The agent captures `Activity.Current` once, on the first pull for streaming. It creates no
activity. With no current activity or no input text, it adds no tags and skips the server-info
request.

| Tag | What it records |
|---|---|
| `gen_ai.conversation.id` | Resolved OpenCode session ID. |
| `gen_ai.response.model` | Model ID from the latest live step start observed for this run. |
| `opencode.model.provider_id` | Provider ID from that same step. |
| `opencode.cost` | Unrounded USD sum of available costs for this run's emitted usage, including recovered usage, answers after background work and zero. It excludes subagent sessions and is not a billing total. |
| `opencode.server.version` | Version from a successful server-info lookup, shared across runs of this agent. |

Missing observations produce no tag. The first eligible run supplies the token for the one
lookup per agent. A failed or cancelled lookup leaves the version unavailable. A successful
lookup remains usable even if the first caller cancels. Other callers can wait for the result
after cancellation. After the lookup, each run checks its own token before setting the version
tag or subscribing.

### Not supported

- The provider ignores `AgentRunOptions`, including `ResponseFormat`.
- Forms and questions do not become MAF interactions. The agent does not answer or cancel
  them. A form can block work even after you cancel your wait.
- Reconnect recovery cannot guarantee complete text or reasoning. A turn can continue while
  some output is missing.

## Build & Test Matrix

The table lists the provider test targets. Each platform also runs the tooling tests on `net10.0`.

| Category | Platform/Type | Status | Description |
|----------|---------------|--------|-------------|
| **🔧 Build** | Cross-Platform | [![CI](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml) | Matrix: Windows, Linux, macOS |
| **🧪 Tests** | Linux | [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-agents-ai/master) | `net10.0`, `net11.0` |
| **🧪 Tests** | Windows | [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-agents-ai/master) | `net472`, `net10.0`, `net11.0` |
| **🧪 Tests** | macOS | [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-agents-ai/master) | `net10.0`, `net11.0` |

## Developing

See [Agent integration](docs/architecture/agent-integration.md) for the boundary between
MAF and OpenCode.

Before a pull request opens, run the local check that
[`docs/engineering/quality-gates.md`](docs/engineering/quality-gates.md) describes; it has the
exact commands.

Contributors and coding agents start at [`AGENTS.md`](AGENTS.md), which routes each kind of work to
its canon; [`GLOSSARY.md`](GLOSSARY.md) defines the terms this repository uses.

See [Contributing](.github/CONTRIBUTING.md) for issues, review and pull requests. CI checks Release
builds and both test projects on Windows, Linux and macOS, with net472 on Windows; these checks do
not prove package publication. [Quality gates](docs/engineering/quality-gates.md#continuous-integration)
own the CI contract, and the [roadmap](docs/ROADMAP.md) records current status and next steps.

## License

Licensed under MIT, see [LICENSE](LICENSE) for the full text. Content derived from the OpenCode .NET
SDK repository carries its own notice in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
