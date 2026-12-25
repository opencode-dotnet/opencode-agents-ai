namespace OpenCode.Agents.AI;

/// <summary>Whether OpenCode sends a failed request to a model again.</summary>
public sealed record SessionRetryDecision
{
    /// <summary>Gets the decision to give up. The turn fails with the error of the request.</summary>
    public static SessionRetryDecision Stop { get; } = new() { Retry = false };

    /// <summary>Gets a value indicating whether OpenCode tries again.</summary>
    public required bool Retry { get; init; }

    /// <summary>Gets how long OpenCode waits before it tries again. A negative time stands for OpenCode's own delay.</summary>
    /// <remarks>When OpenCode would give up, its proposal has no delay. With only <see cref="Retry"/> changed, it tries again at once, up to ten times in a row.</remarks>
    public TimeSpan Delay { get; init; }
}
