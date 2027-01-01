# Your own models, skills and agents

Date: 2027-01-01

Your app can bring its own model endpoint, skills and agents to a session. OpenCode's configuration does not need to know them. All of this
needs the [bridge](permissions-and-hooks.md#load-the-bridge).

## Use your own model endpoint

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

- **Your key stays in your app.** It is sent with each model request of this agent's session and its subagents. It never becomes part of
  OpenCode's configuration, API or files, and another session that names the provider does not reach your address. The address itself can appear
  in an error that OpenCode stores, so do not put a secret into it. OpenCode also stores the error text that your endpoint returns, so an endpoint
  that repeats the key in an error puts it into the session.
- **For a token that expires,** set `Hooks.OnSessionModelRequest`. It runs before each request:

  ```csharp
  OnSessionModelRequest = async (request, token) =>
  {
      if (request.Model.ProviderId == "gateway") { request.Headers["Authorization"] = $"Bearer {await GetTokenAsync(token)}"; }
  },
  ```

  Check the provider first, as in this example. The hook also runs when a subagent uses another provider, which would otherwise get your token.
- **To control retries,** set `Hooks.OnSessionRetry`. OpenCode asks it even after an error that it would not retry by itself, for example an expired
  token. The next attempt calls `OnSessionModelRequest` again:

  ```csharp
  OnSessionRetry = (retry, _) =>
  {
      if (retry.Error.Status == 401 && retry.Attempt == 2) { retry.Decision = new SessionRetryDecision { Retry = true }; }
      return default;
  },
  ```

  `SessionRetryDecision.Stop` gives up immediately. OpenCode's own limit still applies: ten more attempts, or one hour without a network.
- **`Package`** selects the protocol of your endpoint. Under `@opencode/ai/providers/`, use `openai-compatible`, `openai`, `anthropic-compatible`,
  `anthropic`, `google` or `azure`, or one of these: `openai-compatible/responses`, `openai/chat`, `openai/responses`, `google/interactions`,
  `azure/chat`, `azure/responses`, `azure/messages`. With any other package the run fails, because that package could take a key from the server and send
  it to your address. Add such a provider to the server's configuration and use the hook instead.
- **For the effort of a reasoning model,** give the model `Variants` and select one with `ModelRef.Variant`.
- **Choose an ID that OpenCode does not already use.** If the server has a provider or a login with that name in the session's directory, for example
  `openai`, the run fails before the prompt is sent.
- **After a crash of your app,** the session [refuses requests to a model](permissions-and-hooks.md#after-your-app-has-crashed).

The [Own model endpoint](https://github.com/opencode-dotnet/opencode-agents-ai/tree/master/playground/own-endpoint)
sample reads the address, the key and the model from environment variables.

## Add skills and subagents

OpenCode finds the skills and agents of your project by itself, in `.opencode/skills/<name>/SKILL.md` and `.opencode/agents/<name>.md`. Your app can
also bring its own:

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

- **`Skills`** are folders on your app's machine. Each folder with a `SKILL.md` is a skill, and so is every other `.md` file at the top level. The model can
  read the files next to a `SKILL.md` only if the server runs on the same machine. A relative path starts at your app's working directory, which is
  often not the folder that contains the app. For a folder next to your app, use `Path.Combine(AppContext.BaseDirectory, "skills")`.
- **`Agents`** are available to the model as subagents if their `Mode` is `Subagent` or `All`. To use one for the whole session, name it in `Agent`. The
  permission rules in OpenCode's configuration apply to them too, and their own rules come after those.
- **Only your session uses them,** with its subagents, and only during a run. The model of another session cannot use them. It only learns about them if that
  session has its own rule that allows everything, is a fork of yours, or belongs to an earlier run that had a skill or an agent with the same ID.
- **The rules stay in the session.** After the run, OpenCode uses a person's own skill or subagent of the same ID in that session without
  asking, even if their rules say `ask`. This is a known problem: [what you can do](permissions-and-hooks.md#permissions-that-stay-after-a-run).
- **Other people can see them.** During the run, OpenCode's lists and API show their complete definitions to everybody who works in the same directory, and
  a person can select one. A model that knows an agent's name can start a new session with it (`opencode_session_create`). Do not put a secret into
  `System` or a skill. New sessions of other people start with the same agent as before, if there is one to start with and `default_agent` in OpenCode's
  configuration does not name an agent that only your app brings.
- **A session keeps the name of its agent.** If a person continues a session that used one of your agents, OpenCode reports "Agent not found" until they
  select another one. The run ends with the same error if such a session is moved to another directory.
- **Choose an ID that is not already used,** and that nobody else uses during the run. IDs that differ only in upper and lower case conflict: you cannot use
  `Review` if there is a `review`. You cannot replace OpenCode's own `build` or a skill of the project this way.
