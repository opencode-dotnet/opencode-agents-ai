using Microsoft.Extensions.AI;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>
/// Configures new OpenCode sessions, the agent's tools and instructions, and the caller's permission handler.
/// </summary>
public sealed class OpenCodeAgentOptions
{
    /// <summary>Gets or sets the model used when creating an OpenCode session.</summary>
    public ModelRef? Model { get; set; }

    /// <summary>Gets or sets the OpenCode agent profile used for a new session.</summary>
    public string? Agent { get; set; }

    /// <summary>Gets or sets the working directory of a new OpenCode session.</summary>
    public string? Directory { get; set; }

    /// <summary>Gets or sets the permission rules applied to a new session.</summary>
    public IReadOnlyList<PermissionRule>? Permissions { get; set; }

    /// <summary>Gets or sets the title of a new OpenCode session.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the application's own functions that the agent can call. The agent reads the list when it is created.</summary>
    /// <remarks>
    /// A function wrapped in <see cref="ApprovalRequiredAIFunction"/> asks through <see cref="OnPermissionRequest"/> before it
    /// runs. A rule in <see cref="Permissions"/> that matches the function, and not simply every action, takes precedence;
    /// the agent logs a warning when such a rule lets the function run without asking. OpenCode remembers the reply
    /// <c>always</c> and does not ask again for that function in the same session.
    /// </remarks>
    public IReadOnlyList<AIFunctionDeclaration>? Tools { get; set; }

    /// <summary>Gets or sets the instructions that OpenCode adds to the system prompt.</summary>
    public string? Instructions { get; set; }

    /// <summary>Gets or sets the callback that answers an OpenCode permission request.</summary>
    public Func<PermissionRequest, CancellationToken, ValueTask<SessionPermissionReplyRequest>>? OnPermissionRequest { get; set; }
}
