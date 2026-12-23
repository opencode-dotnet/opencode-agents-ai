using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>The application's own model endpoint, as an entry of <c>providers</c> in OpenCode's configuration.</summary>
/// <remarks>
/// The address, the key and the headers stay in the application. It gives them for each request of its own session and the subagents, so
/// OpenCode's configuration, its API and its files never have them.
/// </remarks>
public sealed class OpenCodeProvider
{
    /// <summary>Gets the OpenCode package that speaks the endpoint's protocol, for example <c>@opencode/ai/providers/openai-compatible</c>.</summary>
    /// <remarks>
    /// It is one of these under <c>@opencode/ai/providers/</c>: <c>openai-compatible</c>, <c>openai-compatible/responses</c>, <c>openai</c>,
    /// <c>openai/chat</c>, <c>openai/responses</c>, <c>anthropic-compatible</c>, <c>anthropic</c>, <c>google</c>, <c>google/interactions</c>, <c>azure</c>,
    /// <c>azure/chat</c>, <c>azure/responses</c> or <c>azure/messages</c>. Another package can take a key from the server, and that key would go to this endpoint.
    /// </remarks>
    public required string Package { get; init; }

    /// <summary>Gets the address of the endpoint, as the OpenCode server reaches it.</summary>
    public required Uri BaseUrl { get; init; }

    /// <summary>Gets the models of the endpoint by their ID. <see cref="OpenCodeAgentOptions.Model"/> selects one.</summary>
    public required IReadOnlyDictionary<string, ConfigModel> Models { get; init; }

    /// <summary>Gets the name that OpenCode shows. Unset, it is the provider's ID.</summary>
    public string? Name { get; init; }

    /// <summary>Gets the key. It is sent in the header that the package uses for its key, for example <c>Authorization: Bearer</c> or <c>x-api-key</c>.</summary>
    public string? ApiKey { get; init; }

    /// <summary>Gets more headers for each request.</summary>
    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    /// <summary>Gets more fields for the body of each request. OpenCode's API shows them, so they are no place for a key.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Body { get; init; }
}
