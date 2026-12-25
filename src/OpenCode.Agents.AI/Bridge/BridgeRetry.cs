using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A failed request to a model as the bridge sends it.</summary>
internal sealed record BridgeRetry([property: JsonPropertyName("sessionID")] string SessionId, string Agent, ModelRef Model, SessionStructuredError Error, int Attempt, BridgeRetryDecision Decision);
