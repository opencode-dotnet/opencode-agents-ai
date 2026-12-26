# OpenCode for Microsoft Agent Framework

[![NuGet](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Fpackages%2Fnuget%2FOpenCodeDotNet.Agents.AI%3Fprerelease%3Dtrue)](https://www.nuget.org/packages/OpenCodeDotNet.Agents.AI) [![CI](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=linux%20tests)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-agents-ai/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=windows%20tests)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-agents-ai/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=macos%20tests)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-agents-ai/master) [![Server Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fserver%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=server%20tests)](https://api.localstackfor.net/redirect/test-results/server/opencode-dotnet/opencode-agents-ai/master) [![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/blob/master/LICENSE)

Use [OpenCode](https://github.com/anomalyco/opencode) as an `AIAgent` in your .NET application.

OpenCode brings the tools, permissions, conversation history and subagents of a coding agent. It can read, search and edit a
repository and run commands. Your application decides when to run it, what it may do and how to use its answer.

`OpenCodeAgent` derives from Agent Framework's `AIAgent` and uses the published
[OpenCode SDK for .NET](https://github.com/opencode-dotnet/opencode-sdk-dotnet). So it can be a node in your workflow, beside other agents and your own .NET
code: your graph decides which agent runs next, and OpenCode manages the conversation history and runs the tools.

> **Unofficial.** Maintained by [OpenCode .NET](https://github.com/opencode-dotnet). Not affiliated with or endorsed by the
> [opencode](https://opencode.ai) team.
>
> **Preview.** The API can change before the first stable version.

[Working examples](playground/README.md) · [Workflows](docs/guide/workflows-and-limits.md) · [NuGet](https://www.nuget.org/packages/OpenCodeDotNet.Agents.AI) · [Changelog](CHANGELOG.md) · [Roadmap](docs/ROADMAP.md)

## 👀 Watch two agents fix a bug

![A web page after a run. The first change of the first agent fails a test, the second change passes, and the second agent approves with three remarks.](assets/two-agents-fix-a-bug.png)

One OpenCode agent repairs a small shop, plain .NET code runs the tests, and a second OpenCode agent reviews the change. Here the first change failed
a test, so the workflow sent the output back to the first agent. This is a real run with Claude Haiku 5.5. It took 24 seconds and cost 0.3 cents.

[Run it yourself](playground/workflow/README.md) | [Read the workflow](playground/workflow/OpenCode.Agents.AI.Playground.Workflow/BugWorkflow.cs) |
[Use OpenCode in your application](#-installation)

You can also run it without a model and without cost: choose "No model: prepared answers" on the page.

## 📦 Installation

You need OpenCode 2.6.0 or later. This version was tested with 2.6.7:

```bash
npm install -g @opencode/cli@2.6.7
```

The [OpenCode README](https://github.com/anomalyco/opencode#installation) lists other ways to install it. Then connect a model
provider once: run `opencode`, enter `/connect`, sign in, and close it again.

In a console app for .NET 10 or later, add the package:

```bash
dotnet add package OpenCodeDotNet.Agents.AI --version 0.1.0-preview.1
```

The package is `OpenCodeDotNet.Agents.AI`. The namespace is `OpenCode.Agents.AI`.

## 🚀 Your first agent

> **Before you run the example, choose a test project without secrets.** OpenCode can run commands on the server's machine, with the
> rights of its account. The example only allows the agent to read and search files. Your model provider may receive their contents
> and charge for the request.

Replace the directory with the path of your project:

```csharp
using System;
using System.Threading;
using OpenCode.Agents.AI;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

// Starts a private OpenCode server and stops it at the end.
await using var server = await OpenCodeServer.StartAsync();
using var client = server.CreateClient();

var agent = client.AsAIAgent(new OpenCodeAgentOptions
{
    Directory = "/path/to/your/test-project",
    // The last rule that matches decides.
    Permissions =
    [
        new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny },
        new PermissionRule { Action = "read", Resource = "*", Effect = PermissionEffect.Allow },
        new PermissionRule { Action = "grep", Resource = "*", Effect = PermissionEffect.Allow },
        new PermissionRule { Action = "glob", Resource = "*", Effect = PermissionEffect.Allow },
    ],
});

// A run can wait for a long time, so give it a limit.
using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(5));
var session = await agent.CreateSessionAsync();
Console.WriteLine(await agent.RunAsync("What does this project do? Answer in three sentences.", session, cancellationToken: limit.Token));
```

The agent looks into the project, and the program prints its answer.

- **The server uses your OpenCode login and configuration,** as `opencode` in a terminal does. You can also
  [connect to a server that already runs](docs/guide/sessions-and-runs.md#connect-to-an-existing-server), here or on another machine.
- **If you don't choose a model, OpenCode does,** and that can be an expensive one. Set `Model` to
  [choose one yourself](docs/guide/tools-and-mcp.md#choose-the-model-and-add-mcp-servers).

The next three examples go on in this program. Put their `using` lines at the top of the file.

### Go on in the same conversation

Keep a separate session for each conversation, and pass the same `session` with only the new input:

```csharp
Console.WriteLine(await agent.RunAsync("Which file should I read first?", session, cancellationToken: limit.Token));
```

You can [save the session](docs/guide/sessions-and-runs.md#continue-a-conversation) and go on later, also in another process. Use `RunStreamingAsync` to read the answer while the model writes it.

### Get the answer as an object

`RunAsync<T>` returns the answer as an object of your type:

```csharp
using System.Collections.Generic;

var review = await agent.RunAsync<IReadOnlyList<Finding>>("Look for bugs in this project. List the three worst.", session, cancellationToken: limit.Token);
foreach (var finding in review.Result) { Console.WriteLine($"{finding.File}:{finding.Line} {finding.Problem}"); }

// At the end of the file.
public sealed record Finding(string File, int Line, string Problem);
```

The package checks the form of the answer. Whether the content is right, it cannot know: [what can go wrong](docs/guide/typed-answers.md#what-can-go-wrong).

### Give it your own function

`tools` are functions that run in your app, and `instructions` go into OpenCode's system prompt:

```csharp
using System.ComponentModel;
using Microsoft.Extensions.AI;

[Description("Returns the number of crates in a warehouse.")]
static int GetStock(string warehouse) => 42;

var clerk = client.AsAIAgent(
    tools: [AIFunctionFactory.Create(GetStock, "get_stock")],
    instructions: "You are a stock clerk. Answer in one sentence.");
Console.WriteLine(await clerk.RunAsync("How many crates are in the warehouse north?", cancellationToken: limit.Token));
```

This agent has no rules of its own, so OpenCode's rules hold. To be asked before a function runs, wrap it in
[`ApprovalRequiredAIFunction`](docs/guide/tools-and-mcp.md#add-your-own-functions-and-instructions).

## 🧰 What you can build

| I want to | Go to |
|---|---|
| Combine OpenCode with other agents and .NET code | [Use the agent in a workflow](docs/guide/workflows-and-limits.md#use-the-agent-in-a-workflow), [sample](playground/workflow/README.md) |
| Let agents hand their work over to each other | [Hand over to another agent](docs/guide/workflows-and-limits.md#let-agents-hand-over-to-each-other) |
| Give the agent a function or an instruction for one run only | [Run options](docs/guide/workflows-and-limits.md#run-options) |
| Start a long task now and fetch the answer later | [Fetch a long answer later](docs/guide/sessions-and-runs.md#fetch-a-long-answer-later) |
| Ask a person before the agent acts | [Answer permission requests](docs/guide/permissions-and-hooks.md#answer-permission-requests), [sample](playground/permission-prompt/README.md) |
| Say what the agent may do at all | [Write a rule](docs/guide/permissions-and-hooks.md#write-a-rule) |
| Look at or change each tool call ¹ | [Combine rules and hooks](docs/guide/permissions-and-hooks.md#combine-rules-and-hooks) |
| Change or refuse a prompt, or what the model reads ¹ | [Prompts](docs/guide/permissions-and-hooks.md#change-or-refuse-a-prompt), [one step](docs/guide/permissions-and-hooks.md#change-what-the-model-reads-in-one-step) |
| Send the agent back to work, or tell it something meanwhile ¹ | [Keep it working](docs/guide/permissions-and-hooks.md#keep-the-agent-working), [send a message](docs/guide/permissions-and-hooks.md#send-a-message-while-the-agent-works) |
| Serve several users with one agent | [One session for each user](docs/guide/sessions-and-runs.md#serve-several-users-with-one-agent) |
| Add MCP servers, also for one session only ¹ | [Add MCP servers](docs/guide/tools-and-mcp.md#choose-the-model-and-add-mcp-servers), [for one session](docs/guide/tools-and-mcp.md#keep-mcp-servers-to-one-session) |
| Use a model behind my own address and key ¹ | [Your own model endpoint](docs/guide/models-skills-agents.md#use-your-own-model-endpoint), [sample](playground/own-endpoint/README.md) |
| Bring my own skills and subagents ¹ | [Skills and subagents](docs/guide/models-skills-agents.md#add-skills-and-subagents) |
| Answer the agent's questions | [Questions and forms](docs/guide/tools-and-mcp.md#answer-questions-and-forms) |
| Send files, or show an image that a tool returned | [Attach files](docs/guide/sessions-and-runs.md#attach-files), [read images](docs/guide/tools-and-mcp.md#read-images-that-a-tool-returned) |
| See tokens, cost and traces | [Usage and cost](docs/guide/sessions-and-runs.md#read-usage-and-cost), [traces](docs/guide/sessions-and-runs.md#trace-each-run) |

¹ Needs the [bridge](docs/guide/permissions-and-hooks.md#load-the-bridge), a small OpenCode plugin that this package brings; MCP servers need it only for one session. `AddAgentBridge()` loads it in a server
that your app starts. In a server that runs already, `InstallBridge` writes it into `.opencode/plugins` of the project, and the folder stays there.

## 🔒 Before you use it for real

- **Permissions and hooks are not a sandbox.** For real isolation, run OpenCode in a container.
- **Rules and the permission callback are two things.** The rules decide what runs, what is refused and what is asked about. Without a callback, the agent rejects permission requests with an
  explanation. Actions that the rules allow run without asking. If you leave out `Permissions`, OpenCode's own rules decide, and they allow most actions.
- **Denying `read` for a file does not hide it while `grep` is allowed.** See [what each rule covers](docs/guide/permissions-and-hooks.md#write-a-rule).
- **Start only one run at a time in a session.** Two runs share their functions and callbacks, and a permission request can reach the wrong one.
- **Give each run a time limit.** A run can wait for a queued prompt, for a person or for background work. While you pause the iteration or a callback waits, it keeps the server's events in memory, without a limit.
- **A connection that breaks comes back by itself,** and the run goes on. Some text can be missing then. [What happens when](docs/guide/sessions-and-runs.md#set-a-timeout-and-plan-for-reconnects) the server goes away or starts again.
- **A session keeps its history and its permission rules** on the OpenCode server, also after your app has ended.
- **Reported costs do not include subagents.**

## 📚 Documentation

| I want to | Guide |
|---|---|
| Use an existing server, resume a conversation, fetch a long answer later, send files, set a timeout, read the cost | [Sessions and runs](docs/guide/sessions-and-runs.md) |
| Get the answer as an object of my own type | [Typed answers](docs/guide/typed-answers.md) |
| Give the agent my own functions, choose the model, add MCP servers, answer its questions | [Functions, models and MCP servers](docs/guide/tools-and-mcp.md) |
| Limit what the agent may do, approve actions, inspect or change each tool call and prompt | [Permissions and hooks](docs/guide/permissions-and-hooks.md) |
| Use a model behind my own address and key, bring my own skills and subagents | [Your own models, skills and agents](docs/guide/models-skills-agents.md) |
| Combine OpenCode with other agents and .NET code | [Workflows and limits](docs/guide/workflows-and-limits.md) |

The [playground](playground/README.md) has the workflow with its page and two console samples:
[Permission prompt](playground/permission-prompt/README.md) asks you before a shell command runs, and [Own model endpoint](playground/own-endpoint/README.md) uses a model with your own address and key.

## 🧭 Versions and limits

| | |
|---|---|
| .NET | .NET 10 and later, and .NET Framework 4.7.2 and later. Tested on .NET 10, .NET 11 and, on Windows, .NET Framework. An older .NET gets a build warning and is not supported |
| OpenCode | 2.6.0 or later. The agent refuses a server that reports an older version |
| Microsoft Agent Framework | 1.29.0 |

These limits can affect your design:

- **An answer that you fetch later needs an OpenCode that runs on its own,** and an agent without functions, hooks or anything else that lives in your app.
- **One run cannot change the model.** Set it when you create the agent. Functions, instructions and the form of the answer can change from run to run.
- **System messages are sent as user text.** Put text that the model must trust into `instructions`.
- **Function middleware does not work,** because OpenCode runs the tools. Use hooks instead. Agent middleware works.

[Workflows and limits](docs/guide/workflows-and-limits.md#run-options) explains what to use instead and lists the other differences.

## ✅ Build, test and package status

| Category | Platform/Type | Status | Description |
|----------|---------------|--------|-------------|
| **🔧 Build** | Cross-Platform | [![CI](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml) | Matrix: Windows, Linux, macOS |
| **🧪 Tests** | Linux | [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=linux%20tests)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-agents-ai/master) | `net10.0`, `net11.0` |
| **🧪 Tests** | Windows | [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=windows%20tests)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-agents-ai/master) | `net472`, `net10.0`, `net11.0` |
| **🧪 Tests** | macOS | [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=macos%20tests)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-agents-ai/master) | `net10.0`, `net11.0` |
| **🧪 Tests** | OpenCode server | [![Server Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fserver%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster&label=server%20tests)](https://api.localstackfor.net/redirect/test-results/server/opencode-dotnet/opencode-agents-ai/master) | A real OpenCode with a scripted model, on Linux with `net10.0` |

## 🤝 Help and contributing

- **Questions, bugs and ideas:** search the [issues](https://github.com/opencode-dotnet/opencode-agents-ai/issues) first, then open one. [What a bug report needs](.github/CONTRIBUTING.md#report-a-bug).
- **Vulnerabilities:** privately, as the [security policy](.github/SECURITY.md) says. Never in a public issue.
- **Pull requests:** [Contributing](.github/CONTRIBUTING.md) explains how to work on the code.

## Other OpenCode .NET projects

- [OpenCode SDK for .NET](https://github.com/opencode-dotnet/opencode-sdk-dotnet): control OpenCode directly from C#.
- [OpenCode MCP](https://github.com/opencode-dotnet/opencode-mcp): give OpenCode work from another coding agent.

## License

Licensed under MIT, see [LICENSE](LICENSE) for the full text. Content derived from the OpenCode .NET
SDK repository carries its own notice in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
