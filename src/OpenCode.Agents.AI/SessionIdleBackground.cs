namespace OpenCode.Agents.AI;

/// <summary>Work that still runs in the background while a session is about to stop.</summary>
public sealed record SessionIdleBackground
{
    /// <summary>Gets what it is: <c>shell</c>, <c>subagent</c>, <c>codemode</c>, <c>image</c> or <c>video</c>. A later OpenCode can have more.</summary>
    public required string Kind { get; init; }

    /// <summary>Gets the session that started it: the one that is about to stop, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the job of a script.</summary>
    public string? JobId { get; init; }

    /// <summary>Gets the ID of a shell.</summary>
    public string? ShellId { get; init; }

    /// <summary>Gets the command of a shell.</summary>
    public string? Command { get; init; }

    /// <summary>Gets the session of a subagent.</summary>
    public string? ChildSessionId { get; init; }

    /// <summary>Gets the name of a subagent's agent as a person sees it, for example <c>General</c>. It is not the agent's ID.</summary>
    public string? Agent { get; init; }

    /// <summary>Gets what a subagent does.</summary>
    public string? Description { get; init; }

    /// <summary>Gets the file of an image or a video.</summary>
    public string? Path { get; init; }

    /// <summary>Gets the model that makes an image.</summary>
    public string? Model { get; init; }
}
