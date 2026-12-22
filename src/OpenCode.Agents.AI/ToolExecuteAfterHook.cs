using System.Text.Json;

namespace OpenCode.Agents.AI;

/// <summary>A tool that has run. Either <see cref="Result"/> or <see cref="Error"/> is set, and the hook can replace it.</summary>
public sealed class ToolExecuteAfterHook
{
    /// <summary>Gets the name of the tool that ran.</summary>
    public required string Tool { get; init; }

    /// <summary>Gets the input that the tool ran with.</summary>
    public required JsonElement Input { get; init; }

    /// <summary>Gets or sets the result, or null when the tool failed.</summary>
    public ToolExecuteAfterResult? Result { get; set; }

    /// <summary>Gets or sets the error, or null when the tool did not fail.</summary>
    public ToolExecuteAfterError? Error { get; set; }

    /// <summary>Gets a value indicating whether a script of Code Mode made the call.</summary>
    public bool CodeMode { get; init; }

    /// <summary>Gets the session of the call: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the OpenCode agent that made the call.</summary>
    public required string Agent { get; init; }

    /// <summary>Gets the message that contains the call.</summary>
    public required string MessageId { get; init; }

    /// <summary>Gets the ID of the call.</summary>
    public required string Id { get; init; }
}
