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

    /// <summary>A scheduled task, the notice of its pause and a watched event arrive the same way, but they are not this prompt's work.</summary>
    private static bool IsFromJob(IReadOnlyDictionary<string, JsonElement>? metadata) =>
        metadata is null || (!metadata.ContainsKey("automation")
            && (!metadata.TryGetValue("source", out var source) || source.ValueKind != JsonValueKind.String
                || source.GetString() is not ("automation" or "console.watch")));
}
