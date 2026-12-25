# OpenCode for Microsoft Agent Framework

[![CI](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-agents-ai/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-agents-ai/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-agents-ai/master)

Use [OpenCode](https://github.com/anomalyco/opencode) as an `AIAgent` in your .NET application.

OpenCode brings the tools, permissions, conversation history and subagents of a coding agent. It can read, search and edit a
repository and run commands. Your application decides when to run it, what it may do and how to use its answer. Because
`OpenCodeAgent` is an `AIAgent`, you can also combine it with other agents and your own .NET code in an Agent Framework workflow.

> **Unofficial.** Maintained by [OpenCode .NET](https://github.com/opencode-dotnet). Not affiliated with or endorsed by the
> [opencode](https://opencode.ai) team.

## Try it in your application

You need OpenCode 2.6.0 or later. This version was tested with 2.6.7:

```bash
npm install -g @opencode/cli@2.6.7
```

The [OpenCode README](https://github.com/anomalyco/opencode#installation) lists other ways to install it. Then connect a model
provider once: run `opencode`, enter `/connect`, sign in, and close it again.

`OpenCodeDotNet.Agents.AI` is not published yet. Use the .NET SDK selected by this repository's `global.json`. For a .NET 10 console
app in a folder next to `opencode-agents-ai`, add this reference to the app's project file:

```xml
<ItemGroup>
  <ProjectReference Include="../opencode-agents-ai/src/OpenCode.Agents.AI/OpenCode.Agents.AI.csproj" />
</ItemGroup>
```

The package is `OpenCodeDotNet.Agents.AI`. The namespace is `OpenCode.Agents.AI`.

> **Before you run the example, choose a test project without secrets.** OpenCode can run commands on the server's machine, with the
> rights of its account. The example only allows the agent to read and search files. Your model provider may receive their contents
> and charge for the request.

```csharp
using System;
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

Console.WriteLine(await agent.RunAsync("What does this project do? Answer in three sentences."));
```

The agent reads a few files and then prints its answer. A model can need a minute for that.

- **The server uses your OpenCode login and configuration,** as `opencode` in a terminal does.
- **If you don't choose a model, OpenCode does,** and that can be an expensive one. Set `Model` to
  [choose one yourself](docs/guide/tools-and-mcp.md#choose-the-model-and-add-mcp-servers).
- **If you leave out `Permissions`,** OpenCode's own rules decide. When they require a person's approval, the agent rejects the
  action until your app [answers the request](docs/guide/permissions-and-hooks.md#answer-permission-requests). Actions that they allow
  still run.

## What you can build

| I want to | Guide |
|---|---|
| Use an existing server, resume a conversation, send files, set a timeout, read the cost | [Sessions and runs](docs/guide/sessions-and-runs.md) |
| Get the answer as an object of my own type | [Typed answers](docs/guide/typed-answers.md) |
| Give the agent my own functions, choose the model, add MCP servers, answer its questions | [Functions, models and MCP servers](docs/guide/tools-and-mcp.md) |
| Limit what the agent may do, approve actions, inspect or change each tool call and prompt | [Permissions and hooks](docs/guide/permissions-and-hooks.md) |
| Use a model behind my own address and key, bring my own skills and subagents | [Your own models, skills and agents](docs/guide/models-skills-agents.md) |
| Combine OpenCode with other agents and .NET code | [Workflows and limits](docs/guide/workflows-and-limits.md) |

Two samples run in a console: [Permission prompt](playground/OpenCode.Agents.AI.Playground.PermissionPrompt/README.md) asks you before a shell
command runs, and [Own model endpoint](playground/OpenCode.Agents.AI.Playground.OwnEndpoint/README.md) uses a model with your own address and key.

## Compatibility and limits

| | |
|---|---|
| .NET | .NET 10 and later, and .NET Framework 4.7.2 and later. Tested on .NET 10, .NET 11 and, on Windows, .NET Framework |
| OpenCode | 2.6.0 or later. On an older version, every run fails and says so |
| Microsoft Agent Framework | 1.29.0 |

These limits can affect your design:

- **Permissions and hooks are not a sandbox.** For real isolation, run OpenCode in a container.
- **A session keeps its history and its permission rules** on the OpenCode server, also after your app has ended.
- **An OpenCode agent cannot hand off to another agent,** and there are no background responses.
  [Workflows and limits](docs/guide/workflows-and-limits.md) explains what to use instead and lists the other differences.
- **Reported costs do not include subagents.**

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

## Other OpenCode .NET projects

- [OpenCode SDK for .NET](https://github.com/opencode-dotnet/opencode-sdk-dotnet): control OpenCode directly from C#.
- [OpenCode MCP](https://github.com/opencode-dotnet/opencode-mcp): give OpenCode work from another coding agent.

## License

Licensed under MIT, see [LICENSE](LICENSE) for the full text. Content derived from the OpenCode .NET
SDK repository carries its own notice in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
