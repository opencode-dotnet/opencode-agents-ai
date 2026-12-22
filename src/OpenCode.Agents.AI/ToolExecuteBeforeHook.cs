using System.Text.Json;

namespace OpenCode.Agents.AI;

/// <summary>A tool that is about to run.</summary>
public sealed class ToolExecuteBeforeHook
{
    /// <summary>Gets or sets the name of the tool. Another name sends the call to that tool.</summary>
    public required string Tool { get; set; }

    /// <summary>Gets or sets the input of the tool. The stored call keeps the model's own input.</summary>
    public required JsonElement Input { get; set; }

    /// <summary>Gets a value indicating whether a script of Code Mode makes the call.</summary>
    public bool CodeMode { get; init; }

    /// <summary>Gets the session of the call: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the OpenCode agent that makes the call.</summary>
    public required string Agent { get; init; }

    /// <summary>Gets the message that contains the call.</summary>
    public required string MessageId { get; init; }

    /// <summary>Gets the ID of the call.</summary>
    public required string Id { get; init; }
}
