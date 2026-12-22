using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

internal sealed record BridgePermission([property: JsonPropertyName("sessionID")] string SessionId, string? Agent, string Action, IReadOnlyList<string> Resources,
    IReadOnlyDictionary<string, JsonElement>? Metadata, PermissionSourceTool? Source, string Effect, string? Message);
