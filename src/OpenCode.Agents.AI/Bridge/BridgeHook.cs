using System.Text.Json;

namespace OpenCode.Agents.AI.Bridge;

internal sealed record BridgeHook(string Id, string Name, JsonElement Content);
