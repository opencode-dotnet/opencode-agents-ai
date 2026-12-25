using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>A request to a model that failed. The hook can decide whether OpenCode tries it again.</summary>
public sealed class SessionRetryHook
{
    /// <summary>Gets the model.</summary>
    public required ModelRef Model { get; init; }

    /// <summary>Gets why the request failed.</summary>
    public required SessionStructuredError Error { get; init; }

    /// <summary>Gets the number of the attempt that would come next. After the first failure it is 2.</summary>
    public required int Attempt { get; init; }

    /// <summary>Gets or sets what happens next. It starts with what OpenCode would do.</summary>
    public required SessionRetryDecision Decision { get; set; }

    /// <summary>Gets the session of the request: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the OpenCode agent that works in the session.</summary>
    public required string Agent { get; init; }
}
