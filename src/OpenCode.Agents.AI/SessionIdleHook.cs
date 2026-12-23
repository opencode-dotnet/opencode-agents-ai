namespace OpenCode.Agents.AI;

/// <summary>A session that has nothing more to do and is about to stop.</summary>
public sealed class SessionIdleHook
{
    /// <summary>Gets the session: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the work that still runs in the background.</summary>
    /// <remarks>
    /// When the session's own shell or subagent ends, the session works again and the hook is asked again. What a subagent has started wakes that
    /// subagent, not this session. A shell can run for ever, for example a development server. So wait only for the session's own subagents.
    /// </remarks>
    public required IReadOnlyList<SessionIdleBackground> Background { get; init; }
}
