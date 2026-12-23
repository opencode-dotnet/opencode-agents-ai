namespace OpenCode.Agents.AI;

/// <summary>A session that has nothing more to do and is about to stop.</summary>
public sealed class SessionIdleHook
{
    /// <summary>Gets the session: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the work that still runs in the background. When the session's own shell or subagent ends, it works again and the hook is asked again.</summary>
    public required IReadOnlyList<SessionIdleBackground> Background { get; init; }
}
