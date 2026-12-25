# Permission prompt

The agent wants to run a shell command, and the app asks you in the console first. The code is in
[`Program.cs`](OpenCode.Agents.AI.Playground.PermissionPrompt/Program.cs). You need the .NET SDK from this repository's `global.json`, and OpenCode with a
signed-in model provider, as the [main README](../../README.md) describes.

1. Set the environment variable `OPENCODE_PASSWORD` to a password of your choice.
2. Start a server in a folder with nothing private in it: `opencode serve --port 4096`. The agent works
   in that folder, and OpenCode's default model gets what it reads there.
3. In another terminal with the same variable, run the sample from the root of this repository:

```sh
dotnet run --project playground/permission-prompt/OpenCode.Agents.AI.Playground.PermissionPrompt
```

Answer `y` or `yes` to let the command run once. With any other answer the model learns that you declined
and goes on without the command. To try another prompt, add it after `--` in quotes.

Ctrl+C ends only the sample, and the agent can go on in the server. An app stops the agent when it cancels
the token of the run.

OpenCode runs shell commands without asking by default, so the sample adds a rule to the session that asks
for each one.
