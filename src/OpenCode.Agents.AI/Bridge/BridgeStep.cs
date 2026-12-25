using System.Text.Json.Serialization;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A step that a session is about to take, as the bridge sends it.</summary>
internal sealed record BridgeStep([property: JsonPropertyName("sessionID")] string SessionId, bool First, IReadOnlyList<SessionStepMessage> Messages);
