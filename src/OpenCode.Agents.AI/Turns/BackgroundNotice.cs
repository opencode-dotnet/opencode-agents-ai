using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Recognizes the notice that a background job leaves in its session's inbox when it ends.</summary>
internal static class BackgroundNotice
{
    public static bool Is(SessionInboxEnqueued enqueued) =>
        enqueued.Data.Item is SessionInboxItemSynthetic item && IsFromJob(item.Payload.Metadata);

    public static bool Is(SessionInboxSynthetic queued) => IsFromJob(queued.Payload.Metadata);

    public static bool Is(ISessionMessageInfo message) =>
        message is SessionMessageSynthetic synthetic && IsFromJob(synthetic.Metadata);

    /// <summary>Whether it reports that one of the given subagents was stopped. A report with a result says something else.</summary>
    public static bool IsStoppedSubagent(SessionInboxSynthetic queued, ICollection<string> subagents) =>
        Read(queued.Payload.Metadata, "source") == "subagent" && Read(queued.Payload.Metadata, "state") == "cancelled"
        && Read(queued.Payload.Metadata, "childID") is { } child && subagents.Contains(child);

    /// <summary>A scheduled task, the notice of its pause and a watched event arrive the same way, but they are not this prompt's work.</summary>
    private static bool IsFromJob(IReadOnlyDictionary<string, JsonElement>? metadata) =>
        metadata?.ContainsKey("automation") != true && Read(metadata, "source") is not ("automation" or "console.watch");

    private static string? Read(IReadOnlyDictionary<string, JsonElement>? metadata, string name) =>
        metadata is not null && metadata.TryGetValue(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
