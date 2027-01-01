# Sessions and runs

Date: 2027-01-02

How to connect to a server, keep a conversation, fetch a long answer later, send files, and plan for timeouts, reconnects and costs.

## Connect to an existing server

`OpenCodeServer.StartAsync()` starts a server for your app. You can also run one yourself, on the same machine or another one.
Set the environment variable `OPENCODE_PASSWORD` to a password of your choice, for the server and for your app, and run
`opencode serve --port 4096`. Then connect to it:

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

The agent owns the client here, so disposing the agent disposes the client. To set `Directory` or `Permissions`, pass
`OpenCodeAgentOptions` to the agent. `Directory` is a path on the server's machine. Without it, a new session uses the
working directory of the server process.

## Continue a conversation

Keep a separate session for each conversation. When a loop returns to an agent, pass the same `session` and only the new
input. Each run combines the text of its input messages into one prompt. A run without a message lets the agent continue
from what the session already holds. Use `RunStreamingAsync` to read updates as they arrive.

The first run creates the OpenCode session. Save its ID to resume the conversation later on the same server. For example,
after the code above:

```csharp
var resumed = await agent.CreateSessionAsync(savedSessionId);
using var nextDeadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
var followUp = await agent.RunAsync("Which file should I read first?", resumed,
    cancellationToken: nextDeadline.Token);
Console.WriteLine(followUp.Text);
```

Agent Framework's way to save a session works too: `SerializeSessionAsync` returns JSON that you can store, and `DeserializeSessionAsync` restores the session from it, also in another process and with a new agent.
The JSON contains the session's ID and its `StateBag`. The conversation itself stays on the OpenCode server.

**Only one run at a time works in a session.** Two runs at the same time would share their functions, instructions and callbacks, and a permission request could
reach the wrong callback. So the second one fails with an `InvalidOperationException` before it sends anything. Wait for the first run, or give the second one its
own session. A stream that you stop reading keeps its session until you dispose of it; `await foreach` does that by itself.

Your app can still send a prompt while a [task in the background](#fetch-a-long-answer-later) works: it waits its turn. Runs of two `OpenCodeClient` objects or of two processes do not
notice each other, so use one client for a session.

A continued session stays where it is unless `Directory` belongs to another project: another repository, or a directory
outside one. In the same project it does not move, even if you set another subdirectory, because the model can move its
session into a worktree. A move is permanent.

## Fetch a long answer later

**OpenCode has to run on its own for this.** A server that your app starts with `OpenCodeServer.StartAsync()` ends together with your app, and the work ends with it.

A web request does not have to wait for a task that takes minutes. With `AllowBackgroundResponses`, the run returns as soon as OpenCode has the prompt, with a
continuation token instead of an answer. Ask again with that token until there is none:

```csharp
#pragma warning disable MEAI001 // Microsoft marks continuation tokens as experimental.
var response = await agent.RunAsync("Repair the discount.", session, new AgentRunOptions { AllowBackgroundResponses = true });

while (response.ContinuationToken is { } token)
{
    // Store both as JSON. Another process can go on from here.
    var savedSession = await agent.SerializeSessionAsync(session);
    var savedToken = JsonSerializer.Serialize(token, AgentAbstractionsJsonUtilities.DefaultOptions);

    await Task.Delay(TimeSpan.FromSeconds(10));
    response = await agent.RunAsync(session, new AgentRunOptions { ContinuationToken = token });
}
#pragma warning restore MEAI001

Console.WriteLine(response.Text);
```

Until the answer is complete, `response.Text` is what the agent has written so far. The usage comes with the complete answer only.

- **How long asking takes:** usually a moment, about two seconds if only a shell still works, and up to 15 seconds after a restart of OpenCode.
- **If the agent asks for a permission while nobody is there,** the question waits, without a time limit. The next call with the token passes it to
  `OnPermissionRequest`. If nobody can decide yet, throw an exception in the callback: the call ends with that exception, and the question stays open.
  Any exception does this, also one from a fault in your callback, so nothing is allowed or refused by accident. The same goes for forms. Questions that
  the callback has answered before stay answered. Without a callback, the call refuses the question, so let your `Permissions` decide as much as possible.
- **If OpenCode restarts,** a managed service goes on with the work. A question that waited is gone then, and the agent usually asks again. A plain `opencode serve`
  does not go on, and the call fails with an `InvalidOperationException`. The files that the agent has changed stay changed, and you can continue the session.
- **Cancelling the call does not stop the work.** `client.Sessions.GetSessionClient(sessionId).InterruptAsync()` stops what the agent itself does, and the next call with the
  token returns what it has written. Shells and subagents that it has started in the background go on. To end them as well, list them with
  `client.Experimental.ListJobsAsync` and end each one with `CancelJobAsync`. A subagent then reports that it was cancelled, and the agent answers that once more, unless
  you interrupt it again.
- **Some agents wait for the complete answer as before,** and the log says why: those with functions, hooks, model endpoints, skills, agents or MCP servers for one session,
  and runs with functions, instructions or a response format of their own. These live in your app, and OpenCode would not reach them. A stream does not work in
  the background either.
- **Check whose token it is.** It contains only IDs and a time, but whoever can use it with your agent can read the answer.

## Serve several users with one agent

One agent can serve many users at the same time. Give each user a session of their own. A permission request and a function call always run in the context of the run that caused them, so an `AsyncLocal` tells you whose
they are:

```csharp
using System.Threading;
using OpenCode.Sdk.Models;

var user = new AsyncLocal<string?>();
var agent = client.AsAIAgent(new OpenCodeAgentOptions
{
    OnPermissionRequest = async (request, token) => await AskAsync(user.Value, request, token)
        ? new() { Decision = PermissionReply.Once }
        : new() { Decision = PermissionReply.Reject, Message = "The user said no." },
});

// Where you handle the request of a user, in an async method:
user.Value = "ada";
var response = await agent.RunAsync("Update the README.", session);
```

`request.SessionId` is not enough for this, because it can be the ID of a subagent.

**If your agent has functions and several users work in the same directory, load the [bridge](permissions-and-hooks.md#load-the-bridge).** OpenCode offers the functions of a run to every session in the directory. With the
bridge, each model sees only those of its own user. Without it, a model also calls the functions of the others. The package refuses these calls, so no function runs for the wrong user, but they cost time and money: in our test
with five users and a small model, a run needed 37,000 input tokens instead of 23,000. Without the bridge, give each user a directory.

- **At a server that is already running,** `InstallBridge` installs the bridge only if the run needs it for something else, such as hooks.
- **In Code Mode,** the model sees the functions of all users also with the bridge.

## Attach files

Add a `DataContent` to a message to send bytes, such as an image or a PDF, with the prompt:

```csharp
using Microsoft.Extensions.AI;

var screenshot = new DataContent(await File.ReadAllBytesAsync("error.png"), "image/png") { Name = "error.png" };
var answer = await agent.RunAsync(
    [new ChatMessage(ChatRole.User, [new TextContent("What does this error mean?"), screenshot])], session);
```

A `UriContent` with a `file:` URI names a file on the OpenCode server's machine, one with a `data:` URI holds the bytes, and
one with a `media:` URI is OpenCode's own reference to a file in an earlier message. OpenCode accepts up to 20 MB per
attachment.

The agent throws a `NotSupportedException` for web links and hosted files, because OpenCode's prompt API does not accept
them. Download the file and send its bytes as `DataContent`.

## Set a timeout and plan for reconnects

A busy session queues your prompt, and background work can take a long time, so give each run a cancellation token. A network
inactivity timeout does not limit the duration of a run.

**When you cancel,** stop reading the stream, or your callback fails, the run stops its work on the server: the prompt if it is
still queued, otherwise the turn and the subagents and shells that it started. That takes at most ten seconds. It can also stop
a turn that another client started in the same session in the meantime.

**When the server goes away,** the SDK reconnects and the run continues from the stored messages. After six failed attempts in a
row, about 5 to 15 seconds after the connection dropped, the run ends with an `InvalidOperationException`. You can continue the
session when the server is back. If the network fails without closing the connection, the SDK needs up to 45 seconds to notice.

**When the server restarts,** the result depends on how it runs:

- A managed OpenCode service resumes a turn that its restart interrupted.
- A plain `opencode serve` does not. About 15 seconds after it is back, the run ends with an `InvalidOperationException`.
- If only a subagent or a shell in the background died with the server, you still get the answer, and the log has a warning.
- For a script in the background, nothing shows that it died. Set a timeout for each run if your server can restart by itself.
- If the server goes away while the run waits for the answer to one of its own requests, for example at the end of a turn, the run
  ends with an `OpenCodeTransportException`. You can continue the session.

A reconnect cannot guarantee complete text or reasoning. A turn can continue while some of its output is missing.

While you pause the iteration, or while a permission callback waits, the run buffers events without a limit. Keep reading.

## Get the answer after background work

OpenCode can start a subagent or a shell in the background and answer again when it ends. The run waits for that work and returns
all of these answers. Each one is a separate message with its own ID, so `response.Messages[^1].Text` is the last one. The run does
not wait for persistent shells, such as a development server that the agent started, and does not stop them.

## Read usage and cost

`response.Usage` counts cached input and cache writes as input, and reasoning as output. Each message in which a model step
ended has the cost of that step in dollars:

```csharp
var cost = response.Messages.Sum(message => message.AdditionalProperties?["Cost"] as double? ?? 0);
```

When you stream, the update has the same value in its `AdditionalProperties`. The cost of subagents is not included.

## Trace each run

Use a separate `Activity` for each run, because runs that share one can mix their tags. The agent reads `Activity.Current` once;
when you stream, it does so when you read the first update. It creates no activity of its own. Without a current activity or
without input text, it adds no tags.

| Tag | What it records |
|---|---|
| `gen_ai.conversation.id` | OpenCode session ID |
| `gen_ai.response.model` | Model ID of the latest step in the response |
| `opencode.model.provider_id` | Provider ID of that model |
| `opencode.cost` | Sum of the step costs of the response in dollars, without subagents. It is not a bill. |
