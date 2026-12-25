# Own model endpoint

The agent uses a model behind an address and a key that only this app knows. The code is in
[`Program.cs`](OpenCode.Agents.AI.Playground.OwnEndpoint/Program.cs). You need the .NET SDK from this repository's `global.json`, OpenCode as the
[main README](../../README.md) describes, and an endpoint that speaks OpenAI's Chat Completions. A model
provider that is signed in to OpenCode is not needed.

1. Set three environment variables: `MODEL_URL`, for example `https://gateway.example.com/v1`, `MODEL_KEY` and
   `MODEL_ID`.
2. Run the sample from the root of this repository, in a terminal where `opencode` is found:

```sh
dotnet run --project playground/own-endpoint/OpenCode.Agents.AI.Playground.OwnEndpoint
```

The sample starts its own OpenCode server and ends it again. To try another prompt, add it after `--` in
quotes. The agent works in the folder from which you start the sample, and your endpoint gets what it reads
there.
