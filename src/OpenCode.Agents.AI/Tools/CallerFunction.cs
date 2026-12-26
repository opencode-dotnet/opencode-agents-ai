using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace OpenCode.Agents.AI.Tools;

/// <summary>A function that only the caller of the run can carry out, such as the handover to another agent. The run ends with the call.</summary>
internal sealed class CallerFunction(AIFunctionDeclaration declaration) : RunFunction
{
    private readonly ConcurrentQueue<FunctionCallContent> _calls = new();

    public IReadOnlyCollection<FunctionCallContent> Calls => _calls;

    public override string Name => declaration.Name;

    public override string Description => declaration.Description;

    public override JsonElement JsonSchema => declaration.JsonSchema;

    /// <summary>Why the model hands over. The framework's workflow removes the call before the next agent reads the conversation, and the reason with it.</summary>
    public static string? HandoverReason(FunctionCallContent call) =>
        call.Name.StartsWith("handoff_to_", StringComparison.Ordinal) && call.Arguments?.TryGetValue("reasonForHandoff", out var reason) is true && reason?.ToString()?.Trim() is { Length: > 0 } text
            ? text
            : null;

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var id = $"call_{Guid.NewGuid():N}";
        _calls.Enqueue(new FunctionCallContent(id, Name, arguments.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal)));
        return new($"The application has this call as '{id}' and gives the result later. End your turn now, without more text.");
    }
}
