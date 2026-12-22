using System.Text.Json;

namespace OpenCode.Agents.AI.Bridge;

internal sealed record BridgeToolResult(IReadOnlyList<BridgeToolContent> Content, JsonElement? Output, IReadOnlyDictionary<string, JsonElement>? Metadata);
