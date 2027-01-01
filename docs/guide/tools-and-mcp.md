# Functions, models and MCP servers

Date: 2027-01-02

## Add your own functions and instructions

`AsAIAgent` creates the agent from the client. Its `tools` are functions that run in your app, and `instructions` are added to
OpenCode's system prompt:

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

To choose a model, a directory or a permission callback as well, set `Tools` and `Instructions` in `OpenCodeAgentOptions` and pass
the options instead.

- **Only for one run:** pass functions and instructions [in the run options](workflows-and-limits.md#run-options).
- **Ask before a function runs:** wrap it in `ApprovalRequiredAIFunction`. OpenCode then asks your permission callback first. A rule
  in `Permissions` that names or denies the function, such as one for `*_get_stock`, takes precedence, and the agent logs a warning when such a rule allows the
  function without asking. If your callback answers `Always`, OpenCode does not ask again for that function in the same session.
- **Give each function a unique name.** Your callback and your hooks see the function under the name that you gave it, so they can
  base decisions on it. If OpenCode, an MCP server or a plugin has a tool or a permission with the same name, for example `edit`, the
  agent refuses that tool wherever it would ask your callback or a hook, and logs a warning. If you only set `OnToolExecuteAfter`,
  that tool still runs, but the model does not get its result.
- **What the model gets:** text, JSON and images. If a function throws, the model gets a general error message and your logger gets
  the exception. Pass an `ILoggerFactory` to `AsAIAgent` or to the `OpenCodeAgent` constructor to see it.
- **Who can call it:** only the run's session and its subagents, and only during the run. OpenCode gives a function ten minutes.
- **The prompt gets longer.** With your functions, the model gets every tool directly, including those of all MCP servers in
  OpenCode's configuration. In our measurement, the prompt of a step had about 9,000 tokens instead of 5,000, mostly cached. To keep
  OpenCode's Code Mode, in which the model writes scripts that call the tools, add a rule that allows `execute` to `Permissions`.
- **One run at a time:** two agents that use the same session at the same time share their functions, instructions and callbacks.
  Give each agent its own session.
- **The session keeps the rules.** The agent adds permission rules for your functions to the OpenCode session, so they also apply
  when another client continues it.

## Choose the model and add MCP servers

`OpenCodeAgentOptions` configures the session. This agent uses a specific model and two MCP servers, and asks before the model calls
a tool of one of them:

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

- **To find the names of a model,** run `opencode models` in your project. It prints one model per line as `anthropic/claude-sonnet-5-5`: the part before the first `/` is the `ProviderId`, the rest is the `Id`. In code,
  `client.LanguageModels.ListModelsAsync()` returns the same list.
- **Applied in every run:** `Model`, `Agent`, `Permissions` and `McpServers` also apply when you continue a session. `Title` only
  applies to a session that the agent creates.
- **Your permission rules take precedence.** Each run adds them after the rules that the session already has. They stay in the
  session.
- **An MCP server belongs to a directory.** OpenCode runs it on its own machine, and every session in the same directory can use it,
  also after your run. A server with the same name is replaced, so give different servers different names.
- **If a server cannot start,** the run continues without its tools and logs a warning. `client.McpServers.ListMcpServersAsync` returns
  the reason. The next run does not try again unless you change the server's configuration or restart OpenCode.
- **The first run can take longer,** because it waits until OpenCode has started the servers, one after another.

## Keep MCP servers to one session

Set `McpServersPerSession = true`. OpenCode then runs your servers only during a run, and only its session and subagents can use them.
This needs the [bridge](permissions-and-hooks.md#load-the-bridge).

- **Names must not conflict.** The run fails if the directory already has a server with that name or a similar one, for example
  `shop_eu` next to your `shop`.
- **OpenCode does not ask before such a server is used,** even if your own configuration says that it should. If you want to be
  asked, add a rule with `PermissionEffect.Ask` to `Permissions`, as in the example above.
- **What others can still do during the run:** everybody in the directory can start the server's prompts, which are commands in
  OpenCode, and attach its skills to a prompt. A session from an earlier run with a server of the same name also gets the new server's
  instructions. If nobody else may have access to any of this, give the agent its own OpenCode server.
- **Put the token of each user into `Headers`.** OpenCode stores a sign-in for the name and the address of a server, not for a user, so the next session with both would work with the same account. The agent
  therefore switches OpenCode's sign-in off for these servers. If a server refuses the requests when a run starts, the run continues without its tools and logs a warning; if it begins to refuse later, there is none. To see the log, pass an `ILoggerFactory`
  to `AsAIAgent` or to the constructor of `OpenCodeAgent`. If all your users may share one account, set `OAuth`, for example to
  `McpRemoteConfigOAuth.FromMcpOAuthConfig(new McpOAuthConfig())`. All sessions share an `Identity`, too. Servers without `McpServersPerSession` share a sign-in, too, if they have one.
- **The rules stay in the session.** After the run, OpenCode uses a person's own server of the same name in that session without
  asking, even if their rules say `ask`. This is a known problem: [what you can do](permissions-and-hooks.md#permissions-that-stay-after-a-run).

## Answer questions and forms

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

A form can also contain numbers, yes-or-no fields, multiple choices and links that the user has to open. Return `null` if nobody
answers: the run cancels the form and continues. OpenCode validates the answer, and the run fails if OpenCode rejects it. Fill in a
field's `Default` yourself.

Without the callback, a question is cancelled with an explanation and the model continues without an answer. Any other request for
input is cancelled and fails the run, with two exceptions:

- **OpenCode's web search asks before the first search on a server** whether it may search, and with which provider. Without the
  callback, the search is cancelled, the model continues without it, and the log has a warning. To allow searches, add
  `"websearch": { "provider": "random" }` to OpenCode's configuration, or answer in the callback. The search terms are then sent to an
  external service.
- **An MCP server's own form** is left to other clients, and the run waits for it.

With the callback, you get an MCP server's form while your run calls that server. OpenCode does not say which call caused the form.
Avoid server names that start alike, such as `shop` and `shop_eu`: a run could answer a form that belongs to somebody else, or leave
its own form unanswered.

## Read images that a tool returned

The `Result` of a tool is its text. Its images and files are in the `Files` property of the same result:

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

A file that OpenCode refers to by a link instead of its bytes is a `UriContent`.
