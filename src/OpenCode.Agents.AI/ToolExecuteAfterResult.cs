using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>The result of a tool. The model reads <see cref="Content"/>, and a script of Code Mode gets <see cref="Output"/>, so both can hold a secret.</summary>
public sealed record ToolExecuteAfterResult
{
    /// <summary>Gets the texts and files that the model reads.</summary>
    public IReadOnlyList<IToolContent> Content { get; init; } = [];

    /// <summary>Gets the structured result, which a script of Code Mode gets.</summary>
    public JsonElement? Output { get; init; }

    /// <summary>Gets what OpenCode's clients show about the call. The model does not read it.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
}
