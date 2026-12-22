using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A tool call as the bridge sends it, before the tool runs and, with <see cref="Result"/> or <see cref="Error"/>, after it.</summary>
internal sealed record BridgeToolCall(string Tool, JsonElement Input, [property: JsonPropertyName("codemode")] bool CodeMode,
    [property: JsonPropertyName("sessionID")] string SessionId, string Agent, [property: JsonPropertyName("messageID")] string MessageId, string Id,
    BridgeToolResult? Result, ToolExecuteAfterError? Error);
