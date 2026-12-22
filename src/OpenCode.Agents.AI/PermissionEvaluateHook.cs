using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>A permission that OpenCode is about to decide. The hook can decide it by code.</summary>
public sealed class PermissionEvaluateHook
{
    /// <summary>Gets the action, for example <c>shell</c> or <c>edit</c>. For a function of the application it is the function's name.</summary>
    public required string Action { get; init; }

    /// <summary>Gets what the action is about, for example a command or a path.</summary>
    public required IReadOnlyList<string> Resources { get; init; }

    /// <summary>Gets or sets the decision. It starts with what the rules say. <c>ask</c> goes to <see cref="OpenCodeAgentOptions.OnPermissionRequest"/>.</summary>
    public required PermissionEffect Effect { get; set; }

    /// <summary>Gets or sets the reason, which the model or the person who is asked reads.</summary>
    public string? Message { get; set; }

    /// <summary>Gets more about the action.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; init; }

    /// <summary>Gets the tool call that needs the permission, or null when it is another reason.</summary>
    public PermissionSourceTool? Source { get; init; }

    /// <summary>Gets the session: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the OpenCode agent, or null when no agent needs the permission.</summary>
    public string? Agent { get; init; }
}
