using System.Text.Json;

namespace OpenCode.Agents.AI;

/// <summary>The error of a tool.</summary>
public sealed record ToolExecuteAfterError
{
    /// <summary>Gets what the model reads.</summary>
    public required string Message { get; init; }

    /// <summary>Gets what OpenCode's clients show about the call. The model does not read it.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
}
