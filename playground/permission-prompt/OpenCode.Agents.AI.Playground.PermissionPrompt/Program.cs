// Asks in the console before the agent runs a shell command.

using OpenCode.Agents.AI;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

using var client = new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new UriBuilder { Host = "127.0.0.1", Port = 4096 }.Uri,
    Password = Environment.GetEnvironmentVariable("OPENCODE_PASSWORD"),
});

var agent = client.AsAIAgent(new OpenCodeAgentOptions
{
    // OpenCode runs shell commands without asking unless a rule says otherwise.
    Permissions = [new PermissionRule { Action = "shell", Resource = "*", Effect = PermissionEffect.Ask }],
    OnPermissionRequest = PromptPermission,
});

var prompt = args.FirstOrDefault() ?? "List all files in the current directory with a shell command.";
Console.WriteLine($"User: {prompt}\n");

await foreach (var update in agent.RunStreamingAsync(prompt).ConfigureAwait(false))
{
    Console.Write(update);
}

Console.WriteLine();

static ValueTask<SessionPermissionReplyRequest> PromptPermission(PermissionRequest request, CancellationToken cancellationToken)
{
    Console.WriteLine($"\n[Permission request: {request.Action}] {string.Join(", ", request.Resources)}");
    Console.Write("Approve? (y/n): ");

    // With a message the model goes on without the command. Without one the turn stops.
    var approved = Console.ReadLine()?.Trim().ToUpperInvariant() is "Y" or "YES";
    return ValueTask.FromResult(approved
        ? new SessionPermissionReplyRequest { Decision = PermissionReply.Once }
        : new SessionPermissionReplyRequest { Decision = PermissionReply.Reject, Message = "The user declined." });
}
