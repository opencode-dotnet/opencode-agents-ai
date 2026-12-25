using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>What the application changed, or why it refuses. The bridge leaves alone what is null.</summary>
internal sealed record HookAnswer
{
    public string? Refuse { get; init; }

    public string? Tool { get; init; }

    public JsonElement? Input { get; init; }

    public BridgeToolResult? Result { get; init; }

    public ToolExecuteAfterError? Error { get; init; }

    public string? Effect { get; init; }

    public string? Message { get; init; }

    [JsonPropertyName("baseURL")]
    public string? BaseUrl { get; init; }

    public IReadOnlyDictionary<string, string>? Headers { get; init; }

    public BridgePrompt? Prompt { get; init; }

    public BridgeContextChanges? Context { get; init; }

    public BridgeRetryDecision? Decision { get; init; }

    public IEnumerable<SessionStepMessage>? Messages { get; init; }
}
