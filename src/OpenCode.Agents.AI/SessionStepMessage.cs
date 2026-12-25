using System.Text.Json;

namespace OpenCode.Agents.AI;

/// <summary>A message to the model that is no prompt.</summary>
/// <param name="Text">What the model reads.</param>
public sealed record SessionStepMessage(string Text)
{
    /// <summary>Gets what a person reads about it in OpenCode. Without it, OpenCode does not show the message.</summary>
    public string? Description { get; init; }

    /// <summary>Gets data for the application's own use.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }
}
