using System.Text.Json.Nodes;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>What a model is about to read in a step of the agent. A change holds for this one request.</summary>
/// <remarks>
/// This is the JSON of OpenCode's own request, which has no contract and can change in every version. A function of the application has the name there that OpenCode
/// gives it. An image or another file is only a reference with its type: it can be moved or removed, but its bytes are not here.
/// </remarks>
public sealed class SessionContextHook
{
    /// <summary>Gets the session: the run's, or one of its subagents.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the OpenCode agent that works in the session.</summary>
    public required string Agent { get; init; }

    /// <summary>Gets the model.</summary>
    public required ModelRef Model { get; init; }

    /// <summary>Gets the parts of the system prompt, each with its <c>text</c>.</summary>
    public required JsonArray System { get; init; }

    /// <summary>Gets the conversation, each message with its <c>role</c> and its parts in <c>content</c>.</summary>
    public required JsonArray Messages { get; init; }

    /// <summary>Gets the tools by name, each with its <c>description</c> and <c>input</c>. One can be removed or described in another way, but not renamed or added.</summary>
    public required JsonObject Tools { get; init; }

    /// <summary>Gets the settings, such as <c>temperature</c> or <c>maxTokens</c>. OpenCode passes on any other name to the provider.</summary>
    public required JsonObject Options { get; init; }
}
