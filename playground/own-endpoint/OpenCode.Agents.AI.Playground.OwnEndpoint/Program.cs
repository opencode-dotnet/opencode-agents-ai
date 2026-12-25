// The agent works with a model that only this app knows: its address and its key never become part of OpenCode's configuration.

using OpenCode.Agents.AI;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

var model = Read("MODEL_ID");

// A server of this app, with the small plugin that passes the address and the key on for each request.
var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions().AddAgentBridge()).ConfigureAwait(false);
await using var serverLifetime = server.ConfigureAwait(false);
using var client = server.CreateClient();

var agent = client.AsAIAgent(new OpenCodeAgentOptions
{
    Providers = new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal)
    {
        ["my-endpoint"] = new()
        {
            Package = "@opencode/ai/providers/openai-compatible",
            BaseUrl = new Uri(Read("MODEL_URL")),
            ApiKey = Read("MODEL_KEY"),
            Models = new Dictionary<string, ConfigModel>(StringComparer.Ordinal) { [model] = new() },
        },
    },
    Model = new ModelRef { ProviderId = "my-endpoint", Id = model },
});

var prompt = args.FirstOrDefault() ?? "Say hello in one sentence.";
Console.WriteLine($"User: {prompt}\n");

await foreach (var update in agent.RunStreamingAsync(prompt).ConfigureAwait(false))
{
    Console.Write(update);
}

Console.WriteLine();

static string Read(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : throw new InvalidOperationException($"Set the environment variable {name}.");
