using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>What goes to a model in a step, as the bridge sends it, and as it gets it back.</summary>
internal sealed record BridgeContext([property: JsonPropertyName("sessionID")] string SessionId, string Agent, ModelRef Model, JsonArray System, JsonArray Messages, JsonObject Tools, JsonObject Options);
