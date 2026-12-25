using System.Text.Json.Nodes;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>The parts of the <see cref="BridgeContext"/> that the application changed. One that is null stays as OpenCode has it, and an empty one is empty then.</summary>
internal sealed record BridgeContextChanges(JsonArray? System, JsonArray? Messages, JsonObject? Tools, JsonObject? Options);
