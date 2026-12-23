using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A request to a model as the bridge sends it. With <c>Own</c>, the bridge has added the provider; another one can have the same ID in another directory.</summary>
internal sealed record BridgeModelRequest([property: JsonPropertyName("sessionID")] string SessionId, string Agent, ModelRef Model, string Kind,
    [property: JsonPropertyName("baseURL")] string? BaseUrl, IReadOnlyDictionary<string, string> Headers, bool Own);
