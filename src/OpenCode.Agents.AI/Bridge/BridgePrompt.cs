using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A prompt that a session is about to take, as the bridge sends it and gets it back.</summary>
internal sealed record BridgePrompt([property: JsonPropertyName("sessionID")] string SessionId, [property: JsonPropertyName("messageID")] string MessageId, string Text,
    IReadOnlyList<BridgePromptFile>? Files, IReadOnlyList<PromptAgentAttachment>? Agents, IReadOnlyList<PromptInputSkillAttachment>? Skills, IReadOnlyDictionary<string, JsonElement>? Metadata, string Delivery);
