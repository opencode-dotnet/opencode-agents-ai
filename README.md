# OpenCode Agents AI

[![CI](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml/badge.svg)](https://github.com/opencode-dotnet/opencode-agents-ai/actions/workflows/ci.yml) [![Linux Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Flinux%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/linux/opencode-dotnet/opencode-agents-ai/master) [![Windows Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fwindows%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/windows/opencode-dotnet/opencode-agents-ai/master) [![macOS Tests](https://img.shields.io/endpoint?url=https%3A%2F%2Fapi.localstackfor.net%2Fbadges%2Ftests%2Fmacos%2Fopencode-dotnet%2Fopencode-agents-ai%2Fmaster)](https://api.localstackfor.net/redirect/test-results/macos/opencode-dotnet/opencode-agents-ai/master)

> **Unofficial.** This project is not affiliated with or endorsed by the
> [opencode](https://opencode.ai) team.

Use an [OpenCode](https://github.com/anomalyco/opencode) coding session as a node in your
Microsoft Agent Framework (MAF) workflow. `OpenCodeAgent` derives from MAF's `AIAgent` and
uses the published OpenCode .NET SDK. Your graph decides which agent runs next. OpenCode
manages the conversation history and runs the tools.

## Install and start OpenCode

The agent talks to an OpenCode server. The server is a separate program that you install yourself, on
your machine or another one. This version is built for OpenCode 2.6.7 and was checked against it:

```bash
npm i -g @opencode/cli@2.6.7
```

It needs OpenCode 2.6.0 or newer. On an older one, every run fails and says so.

The [OpenCode README](https://github.com/anomalyco/opencode#installation) lists the other ways to
install it. Then connect a model once and start the server:

1. Run `opencode`, enter `/connect`, sign in to a model provider, and close it again.
2. Set the environment variable `OPENCODE_PASSWORD` to a password of your choice and run
   `opencode serve --port 4096`.

## Use the provider from source

`OpenCodeDotNet.Agents.AI` is not published yet. Use the .NET SDK selected by this repository's
`global.json`. For a .NET 10 console app in a folder next to `opencode-agents-ai`, add this
project reference to the app's project file:

```xml
<ItemGroup>
  <ProjectReference Include="../opencode-agents-ai/src/OpenCode.Agents.AI/OpenCode.Agents.AI.csproj" />
</ItemGroup>
```

Connect to the server that you started. Replace the example endpoint if yours is another one.
To choose the repository, set `OpenCodeAgentOptions.Directory` to its path
on the server and pass the options to the agent as shown under **Answer permission requests**.
If you omit `Directory`, the new session uses the server process's working directory.
Put the server's password in the app's `OPENCODE_PASSWORD` environment variable.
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

When nobody names a model, OpenCode chooses one, and that can be an expensive one. `Model` in `OpenCodeAgentOptions`
sets it: "[Choose the model and add MCP servers](#choose-the-model-and-add-mcp-servers)".

### Continue a conversation

Keep a separate session for each conversation. When a loop returns to a role, pass its
`session` and only the new input. Each run combines the input messages' text into one prompt.
A run without a message lets the agent go on with what the session holds. Use `RunStreamingAsync` to read
updates as they arrive.

The first run creates the OpenCode session. Save its ID to resume the conversation
later on the same server. For example, after the code above:

```csharp
var resumed = await agent.CreateSessionAsync(savedSessionId);
using var nextDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var followUp = await agent.RunAsync("Which file should I read first?", resumed,
    cancellationToken: nextDeadline.Token);
Console.WriteLine(followUp.Text);
```

### Get the answer as an object

`RunAsync<T>` gives you the answer as an object of your type:

```csharp
var review = await agent.RunAsync<IReadOnlyList<Finding>>("Review the last commit. List the problems.", session);
foreach (var finding in review.Result) { Console.WriteLine($"{finding.File}:{finding.Line} {finding.Problem}"); }

// At the end of the file.
public sealed record Finding(string File, int Line, string Problem);
```

`review.Text` is the JSON of the answer and nothing else. What the model writes besides is in the messages, as
`TextReasoningContent`. With `RunStreamingAsync`, set `ResponseFormat` in `AgentRunOptions`; the answer is the last
update.

What can go wrong:

- **The model gives no answer that fits.** It gets the errors and can correct itself, and after its turn it gets one
  reminder. Then the run throws an `InvalidOperationException` with the end of what the model wrote. You can go on
  with the session.
- **A value is wrong.** The package checks the form. The content is the model's: in our tries, one wrote 90 minutes as
  `00:01:30`.
- **A type that cannot be checked.** The run throws before it sends anything and names the part of the schema. The
  usual .NET types work, also a type that contains itself.
- **`Result` throws a `JsonException`.** The check follows the schema that .NET writes, and three things are not in
  it: that a whole number is too large for an `int`, that the text for a `byte[]` is no Base64, and the names of a
  `[Flags]` enum. A rule such as `[EmailAddress]` is not checked either, but `Result` does not look at it.

How it works: OpenCode takes no form for an answer. So the run gives the model a function for it, and adds a request
to call it to your prompt. The function is the package's own: your hooks and your permission callback are not asked
about it, a subagent cannot call it, and it is gone after the run. When the session uses Code Mode, the model calls it
in a script, so you see a call of `execute`.

### Attach files

Add a `DataContent` to a message to send bytes, such as an image or a PDF, with the prompt:

```csharp
using Microsoft.Extensions.AI;

var screenshot = new DataContent(await File.ReadAllBytesAsync("error.png"), "image/png") { Name = "error.png" };
var answer = await agent.RunAsync(
    [new ChatMessage(ChatRole.User, [new TextContent("What does this error mean?"), screenshot])], session);
```

A `UriContent` with a `file:` URI names a file on the OpenCode server's machine, one with a `data:` URI
holds the bytes, and one with a `media:` URI is OpenCode's own reference to a file of an earlier message.
OpenCode accepts up to 20 MB for each attachment. The agent throws a
`NotSupportedException` for web links and for hosted files: OpenCode's prompt API does not take them, and
this package has no other way to pass them on yet.
Download the file and send its bytes as `DataContent`.

### Add your own functions and instructions

`AsAIAgent` creates the agent from the client. Its `tools` are functions that run in your app, and
`instructions` go into OpenCode's system prompt:

```csharp
using System.ComponentModel;
using Microsoft.Extensions.AI;

[Description("Returns the number of crates in a warehouse.")]
static int GetStock(string warehouse) => 42;

var clerk = client.AsAIAgent(
    tools: [AIFunctionFactory.Create(GetStock, "get_stock")],
    instructions: "You are a stock clerk. Answer in one sentence.");
Console.WriteLine(await clerk.RunAsync("How many crates are in the warehouse north?"));
```

To choose a model, a directory or a permission callback as well, set `Tools` and `Instructions` in
`OpenCodeAgentOptions` and pass the options instead.

- **Ask before a function runs:** wrap it in `ApprovalRequiredAIFunction`. OpenCode then asks your
  permission callback first. A rule in `Permissions` that names or denies the function wins, and the agent
  logs a warning when that rule allows it without asking. If your callback answers `Always`, OpenCode does not
  ask again for that function in the same session.
- **Give a function a name of its own.** Your callback and your hooks see it under the name that you gave it, so they can
  decide by it. When OpenCode, an MCP server or a plugin has a tool or a permission of the same name, for example `edit`,
  the agent refuses that one where it would ask your callback or a hook, and your logger gets a warning. With only
  `OnToolExecuteAfter`, that tool runs, and the model gets no result.
- **What the model gets:** text, JSON and images. When a function throws, the model gets a general error
  message and your logger gets the exception. Pass an `ILoggerFactory` to the `OpenCodeAgent`
  constructor to see it.
- **Who can call it:** only the run's session and its subagents, and only while the run lasts. OpenCode
  gives a function ten minutes.
- **A longer prompt:** with your functions, the model gets every tool directly, also those of all MCP
  servers in the OpenCode configuration. In our measurement a step's prompt had about 9,000 instead of
  5,000 tokens, mostly cached. To keep OpenCode's Code Mode, where the model writes scripts that call the
  tools, add a rule that allows `execute` to `Permissions`.
- **One run at a time:** two agents that use one session at the same moment share their functions,
  instructions and callbacks. Give each agent its own session.
- **The session keeps the rules:** the agent adds these permission rules to the OpenCode session, so
  they also apply when another client continues it.

### Choose the model and add MCP servers

`OpenCodeAgentOptions` configures the session. This agent uses its own model and an MCP server, and asks
before the model calls one of the server's tools:

```csharp
using System.Collections.Generic;
using OpenCode.Sdk.Models;

var reader = client.AsAIAgent(new OpenCodeAgentOptions
{
    Model = new ModelRef { ProviderId = "anthropic", Id = "claude-sonnet-5-5" },
    McpServers = new Dictionary<string, IMcpServerConfig>
    {
        ["docs"] = new McpRemoteConfig { Url = "https://docs.example.com/mcp" },
        ["files"] = new McpLocalConfig { Command = ["files-mcp", "--root", "."] },
    },
    Permissions = [new PermissionRule { Action = "docs_*", Resource = "*", Effect = PermissionEffect.Ask }],
});
```

- **In every run:** `Model`, `Agent`, `Permissions` and `McpServers` also apply when you continue a session.
  `Title` applies only to a session that the agent creates.
- **Your permission rules win:** each run puts them after the rules that the session already has, and keeps
  those. They stay in the session.
- **The directory of a continued session:** the agent moves the session only when `Directory` belongs to another
  project: another repository, or a directory outside one. In the same project the session stays where it is, even
  if you set another subdirectory, because OpenCode's model can move its session into a worktree. A move is
  permanent.
- **An MCP server belongs to a directory:** OpenCode runs it on its own machine, and every session in the same
  directory can use it, also after your run. A server with the same name is replaced, so give different servers
  different names.
- **A server for one session only:** set `McpServersPerSession = true`. OpenCode then runs your servers while a run lasts, and only
  its session and subagents can use them. This needs the bridge ([Rules, and hooks for each tool call](#rules-and-hooks-for-each-tool-call)). The
  run fails when the directory has a server of that name, or of a similar one: `shop_eu` beside your `shop`. OpenCode does not ask before
  such a server is used, also where your own configuration says that it should. If you want the question, add a rule with
  `PermissionEffect.Ask` to `Permissions`, as in the example. During the run, everybody in
  the directory can still start a server's prompts, which are commands in OpenCode, and attach its skills to a prompt. A session of an
  earlier run with a server of the same name also gets the instructions of the new one. When nobody else may have any of this, give the
  agent an OpenCode server of its own.
- **When a server cannot start:** the run goes on without its tools and your logger gets a warning.
  `client.McpServers.ListMcpServersAsync` returns the reason. The next run does not try it again, unless
  you changed its configuration or restarted OpenCode.
- **The first run can take longer,** because it waits until OpenCode has started the servers, one after
  another.

### Give it skills and subagents

OpenCode finds the skills and agents of your project by itself, in `.opencode/skills/<name>/SKILL.md` and
`.opencode/agents/<name>.md`. Your app can also bring its own:

```csharp
using OpenCode.Sdk.Models;

await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions().AddAgentBridge());
using var client = server.CreateClient();
var lead = client.AsAIAgent(new OpenCodeAgentOptions
{
    Skills = ["./skills"],
    Agents = new Dictionary<string, ConfigAgent>
    {
        ["release-notes"] = new()
        {
            Description = "Writes release notes from a list of commits.",
            Mode = ConfigAgentMode.Subagent,
            System = "Write one line for each change that a user notices.",
            Permissions = [new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Deny }],
        },
    },
});
```

- **`Skills`** are folders on your app's machine. Each folder with a `SKILL.md` is a skill, and so is every other `.md`
  file at the top. The model can read the files beside a `SKILL.md` only when the server runs on the same machine.
  A relative path starts at your app's working directory, which is often not its own folder. For a folder beside your app,
  use `Path.Combine(AppContext.BaseDirectory, "skills")`.
- **`Agents`** are the model's subagents when their `Mode` is `Subagent` or `All`. To use one for the whole session,
  name it in `Agent`. The permission rules of OpenCode's configuration hold for them too, and their own come after those.
- **Only your session uses them,** with its subagents, and only while a run lasts. The model of another session cannot use
  them. It gets to know them only when that session has a rule of its own that allows everything, is a fork of yours, or
  belongs to an earlier run that had a skill or an agent with the same ID.
- **Other people can see them.** While the run lasts, OpenCode's lists and its API show them with all they have to
  everybody who works in the same directory, and a person can choose one by hand. A model that knows an agent's name can
  start a new session with it (`opencode_session_create`). So put no secret into `System` or a
  skill. New sessions of other people start with the same agent as before, as long as they have one to start with and
  `default_agent` in OpenCode's configuration does not name one that only your app brings.
- **A session keeps the name of its agent.** When a person goes on in a session with one of your agents, OpenCode says
  "Agent not found" until they choose another one. The run ends with the same error when such a session is moved to
  another directory.
- **The ID must be free,** as for a provider, and stay free while the run lasts. `Review` is not free when there is a
  `review`. You cannot change OpenCode's own `build` or a skill of the project this way.
- **It needs the bridge,** as hooks do. "[Rules, and hooks for each tool call](#rules-and-hooks-for-each-tool-call)"
  says how to load it.

### Use your own model endpoint

The agent can use a model behind your own address and key. OpenCode's configuration does not have to know it:

```csharp
using OpenCode.Sdk.Models;

await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions().AddAgentBridge());
using var client = server.CreateClient();
var coder = client.AsAIAgent(new OpenCodeAgentOptions
{
    Providers = new Dictionary<string, OpenCodeProvider>
    {
        ["gateway"] = new()
        {
            Package = "@opencode/ai/providers/openai-compatible",
            BaseUrl = new Uri("https://gateway.example.com/v1"),
            ApiKey = key,
            Models = new Dictionary<string, ConfigModel> { ["coder"] = new() },
        },
    },
    Model = new ModelRef { ProviderId = "gateway", Id = "coder" },
});
```

- **Your key stays in your app.** It goes along with each request of this agent's session and its subagents. OpenCode's
  configuration, API and files never have it, and another session that names the provider does not reach your address.
  The address itself can be in an error that OpenCode stores, so put no secret into it. OpenCode also keeps the text
  with which your endpoint refuses a request, so an endpoint that repeats the key there puts it into the session.
- **For a token that changes,** set `Hooks.OnSessionModelRequest`. It runs before each request:

  ```csharp
  OnSessionModelRequest = async (request, token) =>
  {
      if (request.Model.ProviderId == "gateway") { request.Headers["Authorization"] = $"Bearer {await GetTokenAsync(token)}"; }
  },
  ```

  Ask for the provider first, as here. The hook also runs when a subagent uses another provider, which would get your
  token otherwise.
- **When a request fails,** `Hooks.OnSessionRetry` decides whether OpenCode tries again. OpenCode asks it even after an
  error that it would not repeat, for example an expired token. The next attempt asks `OnSessionModelRequest` again:

  ```csharp
  OnSessionRetry = (retry, _) =>
  {
      if (retry.Error.Status == 401 && retry.Attempt == 2) { retry.Decision = new SessionRetryDecision { Retry = true }; }
      return default;
  },
  ```

  `SessionRetryDecision.Stop` gives up at once. OpenCode's own limit stays: ten more attempts, or an hour without a network.
- **`Package`** names the protocol of your endpoint. Under `@opencode/ai/providers/` it is `openai-compatible`,
  `openai`, `anthropic-compatible`, `anthropic`, `google` or `azure`, or one of these: `openai-compatible/responses`,
  `openai/chat`, `openai/responses`, `google/interactions`, `azure/chat`, `azure/responses`, `azure/messages`. With
  another package the run fails, because it could take a key from the server and send it to your address. Put such a
  provider into the server's configuration and use the hook.
- **The effort of a reasoning model** is a variant: give the model `Variants`, and select one with `ModelRef.Variant`.
- **The ID must be free.** When the server has a provider or a login of that name in the session's directory, for example
  `openai`, the run fails before the prompt.
- **It needs the bridge,** as hooks do. "[Rules, and hooks for each tool call](#rules-and-hooks-for-each-tool-call)"
  says how to load it, and what happens after a crash.

The sample [Own model endpoint](https://github.com/opencode-dotnet/opencode-agents-ai/tree/master/playground/OpenCode.Agents.AI.Playground.OwnEndpoint)
takes the address, the key and the model from environment variables.

### Answer permission requests

Without a callback, the agent rejects permission requests with an explanation. To choose
the reply in your app, replace the agent construction above. This callback declines every request it receives. To approve an action once, return
a reply with `Decision = PermissionReply.Once`.

```csharp
using OpenCode.Sdk.Models;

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

The sample [Permission prompt](https://github.com/opencode-dotnet/opencode-agents-ai/tree/master/playground/OpenCode.Agents.AI.Playground.PermissionPrompt)
asks in the console before a shell command runs.

The callback gets the requests of the session and of its subagents, one after the other and each
request once. Your reply goes to OpenCode unchanged. A rejection without a message stops the turn;
with a message the model continues without the action. If your callback throws, is cancelled or
returns no reply, the agent rejects the request and the run throws your exception.

### Rules, and hooks for each tool call

`Permissions` says what the agent may do at all. `Hooks` runs your code before a tool runs, after it, and when
OpenCode decides a permission. This agent may only read, and one text is replaced before the agent sees it:

```csharp
using OpenCode.Sdk.Models;

await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions().AddAgentBridge());
using var client = server.CreateClient();
var reader = client.AsAIAgent(new OpenCodeAgentOptions
{
    // The last rule that matches decides.
    Permissions =
    [
        new PermissionRule { Action = "*", Resource = "*", Effect = PermissionEffect.Deny },
        new PermissionRule { Action = "read", Resource = "*", Effect = PermissionEffect.Allow },
        new PermissionRule { Action = "grep", Resource = "*", Effect = PermissionEffect.Allow },
        new PermissionRule { Action = "glob", Resource = "*", Effect = PermissionEffect.Allow },
    ],
    Hooks = new OpenCodeHooks
    {
        OnToolExecuteAfter = (call, _) =>
        {
            if (call.Result is { } result)
            {
                call.Result = result with
                {
                    Content = [.. result.Content.Select(part => part is ToolTextContent text ? text with { Text = text.Text.Replace("my-key", "***") } : part)],
                    Output = null,
                };
            }

            return default;
        },
    },
});
```

What you can rely on:

- Your hook is asked before a tool runs, after it, for a permission, and before each request to a model: in this
  session, in its subagents and in scripts, while your run lasts.
- When your hook fails or your app is gone, this is refused, withheld or not sent. Only `OnSessionRetry`,
  `OnSessionIdle` and `OnSessionStep` refuse nothing: OpenCode then goes on by itself.
- It is not asked in other sessions, in automations, or for what a command prints in the background.
- It is not asked after the session was moved to a directory without the bridge. The run then ends with an error, but a
  tool can start and a request can go out before that.
- A plugin or a configuration in the project can switch it off.
- What the agent must never do belongs into `Permissions`. OpenCode enforces these rules itself, also without your app.
- Neither is a sandbox. For real isolation, run OpenCode in a container.

When you forbid only single tools, deny these five too. With them, the model can work without your hooks in another
session:

```csharp
using OpenCode.Sdk.Models;

string[] elsewhere = ["opencode_session_create", "opencode_session_prompt", "opencode_session_move", "automation_create", "automation_update"];
var rules = elsewhere.Select(tool => new PermissionRule { Action = tool, Resource = "*", Effect = PermissionEffect.Deny }).ToList();
```

How to use hooks:

- **They need a bridge in the server:** a small plugin that this package brings. `AddAgentBridge()` loads it in a
  server that your app starts. For a server that runs already, set `InstallBridge = true` on the agent: the run
  then writes the plugin into `.opencode/plugins` of the session's directory. Without the bridge, a run with hooks
  fails before the prompt.
- **Throw to refuse.** The model reads the message of an `OpenCodeToolException`; any other exception goes to your
  logger, and the model gets a general text.
- **Give the agent sessions of its own,** not one that people also use by hand. After a crash of your app, the session
  stays refused for exactly the things that your hooks were asked about, until the app runs there again: its tools, with
  `OnSessionPrompt` its prompts, or with `Providers`, `OnSessionModelRequest` or `OnSessionContext` every request to a model. Without the app,
  fork the session. The permission rules of your runs stay in the session, too. After a run with `McpServersPerSession` and a server `shop`, OpenCode
  uses a person's own server `shop` there without asking, also where their rules say `ask`.

#### Change or refuse a prompt

`Hooks.OnSessionPrompt` runs before OpenCode stores a prompt: yours, one that the model writes for a subagent, or one of
another client in the session. What it takes out is never stored, and no model reads it:

```csharp
var hooks = new OpenCodeHooks
{
    OnSessionPrompt = (prompt, _) =>
    {
        prompt.Text = System.Text.RegularExpressions.Regex.Replace(prompt.Text, "CUST-[0-9]+", "CUST-***");
        return default;
    },
};
```

Throw an `OpenCodeToolException` to refuse a prompt. Your own run then fails with its message. For a subagent, the model
gets an error and goes on. A prompt has its files too: look at `Files` when they can have what must not go out.

#### Change what the model reads in one step

`Hooks.OnSessionContext` gets everything that the model is about to read: the system prompt, the conversation, the tools and the settings. A change holds
for this one request, and OpenCode does not store it:

```csharp
var hooks = new OpenCodeHooks
{
    OnSessionContext = (context, _) =>
    {
        context.Options["temperature"] = 0;
        context.Tools.Remove("webfetch"); // The model does not know this tool then.
        return default;
    },
};
```

- **It does not keep a secret out for good.** The conversation still has the original, and so have the requests in which OpenCode writes a title or
  compacts a long conversation; it does not ask this hook about those. Take a secret out before OpenCode stores it: with `OnSessionPrompt` from a
  prompt, and with `OnToolExecuteAfter` from a tool's result.
- **To refuse such a request,** throw in `OnSessionModelRequest` when its `Kind` is `title` or `compaction`. Without its compaction, a conversation that has
  become too long cannot go on: the run fails, and so does every later run in that session.
- **Keep the beginning the same.** Providers keep the beginning of a request in a cache and charge less for it. When you change the system prompt, the tools or an
  old message in another way in each step, for example with the time, you pay the full price for the whole conversation each time.
- **This is OpenCode's own JSON,** without a contract. It can change with every version.
- **The whole request goes to your app in each step,** and what you changed goes back. When you only want to add a message, use
  [`OnSessionStep`](#tell-the-agent-something-while-it-works): it is asked in each step too, and the message then stays in the conversation.

#### Keep the agent working

The agent stops when it thinks that it is done. The plain way to send it back is a loop of runs:

```csharp
var response = await agent.RunAsync("Repair the failing tests.", session);
for (var round = 0; round < 5 && await TestsFailAsync(); round++) { response = await agent.RunAsync("The tests still fail.", session); }
```

`Hooks.OnSessionIdle` does it inside one run, so you get one response. It needs the bridge, as all hooks do:

```csharp
var rounds = 0; // Set it back before the next run.
#pragma warning disable OPENCODE001 // OpenCode marks this hook as experimental and can change it in every version.
var hooks = new OpenCodeHooks
{
    OnSessionIdle = async (idle, token) =>
    {
        // Subagents stop too. One of this session that still works can change the result, and its report starts this session again.
        if (idle.SessionId != session.SessionId || idle.Background.Any(work => work.Kind == "subagent" && work.SessionId == idle.SessionId)) { return; }
        if (rounds++ < 5 && await TestsFailAsync())
        {
            await client.Sessions.GetSessionClient(idle.SessionId).AddSyntheticMessageAsync(new() { Text = "The tests still fail." }, cancellationToken: token);
        }
    },
};
#pragma warning restore OPENCODE001
```

**Always set a limit, as here.** OpenCode has none: after each message it asks again, and an agent that cannot do it works,
and costs money, until you cancel the run.

#### Tell the agent something while it works

`Hooks.OnSessionStep` runs before each step and can give the model a message, also when no tool ran. The message stays in
the session, so add one only when there is something new:

```csharp
var clock = System.Diagnostics.Stopwatch.StartNew();
var told = false;
#pragma warning disable OPENCODE001 // OpenCode marks this hook as experimental and can change it in every version.
var hooks = new OpenCodeHooks
{
    OnSessionStep = (step, _) =>
    {
        // Subagents take steps too, and only the one that takes this step reads the message.
        if (!told && step.SessionId == session.SessionId && clock.Elapsed > TimeSpan.FromMinutes(10))
        {
            told = true;
            step.Messages.Add(new("Ten minutes are over. Finish what you have."));
        }

        return default;
    },
};
#pragma warning restore OPENCODE001
```

### Questions and forms

Set `OnFormRequest` to answer when the agent asks a question, or when an MCP server or a tool needs input:

```csharp
using OpenCode.Sdk.Models;

var options = new OpenCodeAgentOptions
{
    OnFormRequest = (form, token) =>
    {
        // This example asks for text only. Nobody answers any other form.
        if (!form.Fields.All(field => field is FormStringField)) { return ValueTask.FromResult<SessionFormReplyRequest?>(null); }

        var answer = new Dictionary<string, FormValue>();
        foreach (var question in form.Fields.OfType<FormStringField>())
        {
            Console.WriteLine(question.Description ?? question.Title);
            foreach (var option in question.Options ?? []) { Console.WriteLine($"- {option.Value} ({option.Label})"); }
            var text = Console.ReadLine();
            if (!string.IsNullOrEmpty(text)) { answer[question.Key] = FormValue.FromText(text); }
        }

        return ValueTask.FromResult<SessionFormReplyRequest?>(new SessionFormReplyRequest { Answer = answer });
    },
};
```

A form can also have numbers, yes-or-no fields, several choices and links that the user has to open. Return
`null` when nobody answers: the run cancels the form and goes on. OpenCode checks the answer, and the run fails
when it refuses it. Fill in a field's `Default` yourself.

Without the callback, a question is cancelled with an explanation and the model goes on without an answer. Any
other request for input is cancelled and fails the run, except for the two below.

- **OpenCode's web search asks before the first search on a server** whether it may search, and with which provider.
  Without the callback that search is cancelled, the model goes on without it, and the log has a warning. To allow
  searches, put `"websearch": { "provider": "random" }` into OpenCode's configuration, or answer in the callback. The
  words of a search then go to a service outside.
- **An MCP server's own form** is left to other clients, and the run waits for it.

With the callback you get an MCP server's form while your run calls that server. OpenCode does not say whose call caused it, so do not
use two servers of which one name begins like the other, such as `shop` and `shop_eu`: a run could then answer a form of
somebody else, or leave its own to others.

### Show an image that a tool returned

A tool's `Result` is its text. Its images and files are in the `Files` of the same result:

```csharp
using Microsoft.Extensions.AI;

foreach (var result in response.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>())
{
    if (result.AdditionalProperties?["Files"] is IReadOnlyList<AIContent> files)
    {
        foreach (var image in files.OfType<DataContent>().Where(file => file.HasTopLevelMediaType("image")))
        {
            Console.WriteLine($"{image.Name}: {image.MediaType}, {image.Data.Length} bytes");
        }
    }
}
```

A file that OpenCode names with a link instead of its bytes is a `UriContent`.

### Usage and cost

`response.Usage` counts cached input and cache writes as input, and reasoning as output. Each
message in which a model step ended has the step's cost in dollars:

```csharp
var cost = response.Messages.Sum(message => message.AdditionalProperties?["Cost"] as double? ?? 0);
```

The cost of subagents is not included.

### Set a deadline and plan for reconnects

A busy session queues your prompt, and background work can take long, so give each run a
cancellation token. A network inactivity timeout is not a run deadline.

When you cancel, stop reading the stream, or your callback fails, the run stops its work on the
server: the prompt if it is still queued, otherwise the turn and the subagents and shells that it
started. That takes at most ten seconds. It can also stop a turn that another client started in the
same session in the meantime.

If the server goes away, the SDK reconnects and the run goes on with the stored messages. After six
failed attempts in a row (about 5 to 15 seconds after a drop) the run ends with an
`InvalidOperationException`, and you can continue the session when the server is back. If the network
fails without closing the connection, the SDK needs up to 45 seconds to notice. A managed OpenCode
service resumes a turn that its restart interrupted. A plain `opencode serve` does not: about 15 seconds
after it is back, the run ends with an `InvalidOperationException`. When only a subagent or a shell in the
background has died with it, you get the answer, and the log has a warning. For a script in the background nothing
shows that it has died, so give each run a time limit when your server can restart by itself.
When the server goes away exactly while the run waits for the answer to one of its own requests, for example at the end of
a turn, the run does not go on: it ends with an `OpenCodeTransportException`, and you can continue the session.

While you pause iteration or a permission callback waits, the run buffers events without a limit, so
keep reading.

### Get the answer after background work

OpenCode can start a subagent or a shell in the background and answer again when it ends. The run
waits for that work and returns all of these answers. Each answer is a separate message with its
own ID, so `response.Messages[^1].Text` is the last one. The run does not wait for persistent
shells, such as a development server that the agent started, and does not stop them.

### Trace each invocation

Use a distinct `Activity` for each invocation. Sharing one can mix tags from different turns.
The agent captures `Activity.Current` once, on the first pull for streaming. It creates no
activity. With no current activity or no input text, it adds no tags.

| Tag | What it records |
|---|---|
| `gen_ai.conversation.id` | Resolved OpenCode session ID. |
| `gen_ai.response.model` | Model ID of the latest step in the response. |
| `opencode.model.provider_id` | Provider ID of that model. |
| `opencode.cost` | Sum of the step costs of the response in dollars, without subagents. It is not a bill. |

### Not supported

- A `system` message is sent as user text, with the text of all other messages. Put text that the model must
  trust into `instructions`.
- Of `AgentRunOptions`, the provider uses `ResponseFormat` and ignores the rest, but it refuses a
  `ContinuationToken`: it never gives one. With `AllowBackgroundResponses`, a run still returns the
  complete answer. MAF's handoff orchestration gives an agent its handoff functions there, so another
  agent can hand off to an OpenCode agent, but an OpenCode agent cannot hand off to another one. Give it
  the other agent as a function instead, with MAF's `AsAIFunction()` in `tools`: the OpenCode agent
  calls the other one and goes on with its answer.
- MAF's function middleware refuses an OpenCode agent, because OpenCode runs the tool loop. Agent
  middleware works.
- Reconnect recovery cannot guarantee complete text or reasoning. A turn can continue while
  some output is missing.
- When a model ends a text or its reasoning with something else than it streamed, the answer keeps what was streamed. The final text
  is in the `RawRepresentation` of the update for `session.text.ended` or `session.reasoning.ended`.

## Build & Test Matrix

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
