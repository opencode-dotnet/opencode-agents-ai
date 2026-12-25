namespace OpenCode.Agents.AI;

/// <summary>A step that the agent is about to take: one request to the model, and the tools that it calls.</summary>
public sealed class SessionStepHook
{
    /// <summary>Gets the session: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets a value indicating whether it is the first step since the session began to work.</summary>
    public required bool First { get; init; }

    /// <summary>Gets the messages that the model reads before this step. They stay in the session. A plugin of the server can have added some already.</summary>
    public required IList<SessionStepMessage> Messages { get; init; }
}
