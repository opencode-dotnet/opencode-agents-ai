using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>A request that OpenCode is about to send to a model.</summary>
public sealed class SessionModelRequestHook
{
    /// <summary>Gets the model. A subagent, or an agent of the project, can use another provider than the run.</summary>
    public required ModelRef Model { get; init; }

    /// <summary>Gets what the request is for: <c>primary</c>, <c>title</c>, <c>compaction</c> or <c>generate</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>Gets or sets the address of the endpoint. Null when OpenCode uses the one of the provider's package. An address that is there can be changed, but not removed: that refuses the request.</summary>
    /// <remarks>When the provider belongs to the server and has a key there, OpenCode sends that key to the new address.</remarks>
    public Uri? BaseUrl { get; set; }

    /// <summary>Gets the headers. A change goes out with this request. The name of a header is not case-sensitive.</summary>
    /// <remarks>They have the key of a provider in <see cref="OpenCodeAgentOptions.Providers"/>, but no key and no header of a provider that the server itself knows.</remarks>
    public required IDictionary<string, string> Headers { get; init; }

    /// <summary>Gets the session of the request: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the OpenCode agent that works in the session.</summary>
    public required string Agent { get; init; }
}
