# Two agents fix a bug

Pick a bug in a small shop and press **Start**. One OpenCode agent repairs the code, plain .NET code runs the tests, and a second agent reviews. If the
tests fail, their output goes back to the first agent.

## What it shows

| On the page | In the code |
|---|---|
| Write, Test and Review, live | An OpenCode agent is a step of a workflow, beside plain .NET code: [`BugWorkflow.cs`](OpenCode.Agents.AI.Playground.Workflow/BugWorkflow.cs), about 50 lines. Start reading there |
| Write may edit and has to ask, Review may only read | Two sets of `Permissions` |
| **Allow once** or **Deny** | `OnPermissionRequest`, answered on the page: [`BugRun.cs`](OpenCode.Agents.AI.Playground.Workflow/BugRun.cs) |
| A second round of Write | The workflow goes back to the same session, at most three times: [`TestStep.cs`](OpenCode.Agents.AI.Playground.Workflow/TestStep.cs) |
| The review as a C# object | A typed answer inside a workflow |
| Cost, time and the link to the trace | One trace for all steps |

**Why does the first try fail?** Because it is meant to. Write gets one half of the bug as a customer would tell it, and it may not read the tests. The other half is a
rule that only the tests know. So you see how a workflow deals with a wrong answer. A model can still guess the rule, and then there is only one round. The bugs are in
[`Bug.cs`](OpenCode.Agents.AI.Playground.Workflow/Bug.cs).

The review can have remarks although it approves. They are what the model really says.

## Run it

You need the .NET SDK from this repository's `global.json`, and OpenCode on your `PATH`. You do not need Docker.

```sh
dotnet run --project playground/workflow/OpenCode.Agents.AI.Playground.Workflow.AppHost
```

Open the dashboard with the login link in the console, and there the link of `workflow`. Then choose a model and a bug, and press **Start**. Write asks before each change of
a file, so stay on the page.

- **What it uses:** your own OpenCode with your logins, as a server of its own that ends with the app. The first build fetches Aspire's command line, about 170 MB, when `aspire`
  is not on your `PATH`.
- **What it costs:** with a small model, a run cost less than a cent in our tests. The page shows the cost that OpenCode reports.
- **What the agents can touch:** a copy of the [shop](shop/) in your temporary folder, new for each run. The rules of the agents allow nothing outside it without a question, but they are
  no sandbox.
- **Without a login:** OpenCode lists the free models that it offers. We have not tried this scenario with one of them.
- **Without a model:** choose "No model: prepared answers". Only the words of the model are prepared then, and only for the first bug. OpenCode, its tools, the tests and the
  workflow are real.
- **If `opencode` shows "Failed to start",** it is not on your `PATH`.

The page listens on `127.0.0.1` only and has no login. Everybody who can open it can start a run with your account.
