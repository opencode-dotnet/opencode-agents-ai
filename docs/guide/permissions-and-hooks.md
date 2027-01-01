# Permissions and hooks

Date: 2027-01-02

`Permissions` limits what the agent may do. `OnPermissionRequest` lets your app answer when OpenCode has to ask. `Hooks` runs your code
before and after a tool, for prompts and for requests to a model.

**None of these is a sandbox.** For real isolation, run OpenCode in a container.

## Write a rule

A rule has an `Action`, a `Resource` and an `Effect`. The last rule that matches decides. In both texts, `*` stands for any characters, also `/`, and `?` for one.

| `Action` | Covers | `Resource` is | Example |
|---|---|---|---|
| `read` | Reading a file | Its path, relative to the session's directory | `secrets/*` |
| `edit` | Creating, changing and deleting files | The path | `docs/*.md` |
| `shell` | Commands | The command with its arguments; each part of a combined one is checked | `git status *` |
| `grep` | Searching in files | **The text that it looks for, not the file** | `TODO*` |
| `glob` | Listing files by name | The name pattern that it looks for | `**/*.cs` |
| `external_directory` | Files and commands outside the project | The other directory | `/srv/shared/*` |
| `webfetch` | Opening a web page | Its address | `https://learn.microsoft.com/*` |
| `websearch` | Searching the web | The search text | `dotnet *` |
| `subagent`, `skill` | Starting a subagent, loading a skill | Its ID | `explore` |
| `<server>_<tool>` | A tool of an MCP server | Always `*` | Action `docs_*` for all tools of `docs` |
| `*_<function>` | [Your own function](tools-and-mcp.md#add-your-own-functions-and-instructions) | Always `*` | Action `*_get_stock`. Without `*_`, the rule does nothing, and the agent logs a warning |

- **A wrong name blocks nothing, and nobody tells you.** `bash`, for example, is not the action for commands. So first deny `*` for `*`, and then allow what the agent needs, as in the
  [example below](#combine-rules-and-hooks). Write actions in lower case: only on Windows, case makes no difference.
- **Denying `read` for a file does not protect it.** With `read` denied for `*.env`, `grep` for `key=` can still print that line of the file, and a command such as `cat .env` prints all of it. To
  protect a file, also deny `grep` and `shell` for `*`, or keep the file out of the directory.
- **Write the full path** of a directory outside the project. OpenCode replaces `~` only in its own configuration.

OpenCode's documentation has the [complete list](https://opencode.ai/docs/permissions).

## Permissions that stay after a run

With `McpServersPerSession`, `Skills` or `Agents`, the agent adds rules to the session that allow your MCP servers, skills and agents, and removes them when
the run ends. They stay in these sessions:

- **The session of a run in which your app crashed** or lost the connection to OpenCode.
- **The session of a subagent** that the run has started, and a fork of your session that somebody made during the run. Both have a copy of the rules.
- **A session that had a run with `0.1.0-preview.2` or older.**

If such a session later finds another MCP server, skill or subagent of the same name, for example one that a user has added to the project, OpenCode
uses it without asking, even if the user's own rule says `ask`. Start a new session, or remove the rules:

```csharp
using System.Linq;
using OpenCode.Sdk.Models;

var stored = client.Sessions.GetSessionClient(session.SessionId!);
var rules = (await stored.GetAsync()).Session.Permissions ?? [];
await stored.UpdateAsync(new SessionUpdateRequest { Permissions = rules.Where(rule => rule.Effect != PermissionEffect.Allow).ToList() });
```

This removes every rule of the session that allows something. Your next run adds yours again.

## Answer permission requests

Agent Framework puts approval requests into the response, and you answer them with the next run. Here, a callback answers while the run waits. OpenCode asks in the middle of its work, sometimes
several times for one tool call, and continues only after the answer. So you never find a `ToolApprovalRequestContent` in the response.

Without a callback, the agent rejects permission requests with an explanation. Actions that OpenCode's rules already allow still run.
This callback rejects every request. To approve an action once, return a reply with `Decision = PermissionReply.Once`.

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

The [Permission prompt](https://github.com/opencode-dotnet/opencode-agents-ai/tree/master/playground/permission-prompt)
sample asks in the console before a shell command runs.

The callback gets the requests of the session and its subagents, one at a time and each request once. Your reply goes to OpenCode
unchanged. A rejection without a message stops the turn; with a message, the model continues without the action. If your callback throws,
is cancelled or returns no reply, the agent rejects the request and the run throws your exception.

If one agent serves several users, [this is how the callback knows whom to ask](sessions-and-runs.md#serve-several-users-with-one-agent).

## Combine rules and hooks

This agent may only read, and one text is replaced before the agent sees it:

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

OpenCode enforces `Permissions` itself, even when your app is not running. Put everything that the agent must never do there.

If you only deny individual tools, deny these five as well. With them, the model can work in another session, without your hooks:

```csharp
using OpenCode.Sdk.Models;

string[] elsewhere = ["opencode_session_create", "opencode_session_prompt", "opencode_session_move", "automation_create", "automation_update"];
var rules = elsewhere.Select(tool => new PermissionRule { Action = tool, Resource = "*", Effect = PermissionEffect.Deny }).ToList();
```

## What the hooks guarantee

- OpenCode asks your hook before and after a tool runs, for a permission, and before each request to a model. This covers the session, its
  subagents and scripts, for the duration of your run.
- If your hook fails or your app is gone, the action is refused, the result is withheld, or the request is not sent. The exceptions are
  `OnSessionRetry`, `OnSessionIdle` and `OnSessionStep`: they refuse nothing, and OpenCode continues with its default behavior.

What they do not cover:

- Other sessions, automations, and what a command prints in the background.
- A session that was moved to a directory without the bridge. The run then ends with an error, but a tool can start and a request can be
  sent before that.
- A plugin or a configuration in the project can disable the hooks.

## Load the bridge

Hooks, your own model endpoint, skills, agents and MCP servers for one session need the bridge, a small OpenCode plugin that is part of this
package.

- **If your app starts the server,** call `AddAgentBridge()`, as in the example above.
- **For an existing server,** set `InstallBridge = true` on the agent. The run then writes the plugin into `.opencode/plugins` in the
  session's directory. The folder stays there after the run, for every session in that directory. It has its own `.gitignore`, so git does not show it.

Without the bridge, a run that needs it fails before the prompt is sent.

## Refuse an action

Throw an `OpenCodeToolException` to refuse an action. The model reads its message. Any other exception goes to your logger, and the model gets
a general message.

## After your app has crashed

Give the agent its own sessions, not sessions that people also use. After a crash, the session keeps refusing exactly the actions that your
hooks were asked about, until your app runs there again:

- its tools
- its prompts, if you set `OnSessionPrompt`
- every request to a model, if you set `Providers`, `OnSessionModelRequest` or `OnSessionContext`

To continue without the app, fork the session. The permission rules from your runs stay in the session too.

## Change or refuse a prompt

`Hooks.OnSessionPrompt` runs before OpenCode stores a prompt: yours, one that the model writes for a subagent, or one from another client in the
session. Anything that the hook removes is never stored, and no model reads it:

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

Throw an `OpenCodeToolException` to refuse a prompt. Your own run then fails with its message. For a subagent, the model gets an error and
continues. A prompt can also contain files: check `Files` if they may contain sensitive data.

## Change what the model reads in one step

`Hooks.OnSessionContext` gets everything that the model is about to read: the system prompt, the conversation, the tools and the settings. A
change applies to this one request only, and OpenCode does not store it:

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

- **It does not remove a secret permanently.** The conversation still contains the original, and so do the requests in which OpenCode writes a
  title or compacts a long conversation; it does not ask this hook about those. Remove a secret before OpenCode stores it: with
  `OnSessionPrompt` from a prompt, and with `OnToolExecuteAfter` from a tool result.
- **To refuse such a request,** throw in `OnSessionModelRequest` when its `Kind` is `title` or `compaction`. Without compaction, a conversation
  that has become too long cannot continue: the run fails, and so does every later run in that session.
- **Keep the beginning stable.** Providers cache the beginning of a request and charge less for it. If you change the system prompt, the tools or
  an old message differently in each step, for example by adding the time, you pay the full price for the whole conversation every time.
- **This is OpenCode's own JSON,** without a stability guarantee. It can change with every version.
- **The whole request is sent to your app in each step,** and your changes are sent back. If you only want to add a message, use
  [`OnSessionStep`](#send-a-message-while-the-agent-works). It also runs in each step, and the message stays in the conversation.

## Keep the agent working

The agent stops when it considers its work done. The simple way to send it back is a loop of runs:

```csharp
var response = await agent.RunAsync("Repair the failing tests.", session);
for (var round = 0; round < 5 && await TestsFailAsync(); round++) { response = await agent.RunAsync("The tests still fail.", session); }
```

`Hooks.OnSessionIdle` does this within one run, so you get one response:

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

**Always set a limit, as in this example.** OpenCode has none: it asks again after each message. An agent that cannot complete the task keeps
working, and keeps costing money, until you cancel the run.

## Send a message while the agent works

`Hooks.OnSessionStep` runs before each step and can send the model a message, even when no tool ran. The message stays in the session, so add
one only when there is something new:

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
