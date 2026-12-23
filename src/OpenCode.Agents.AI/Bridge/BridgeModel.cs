using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>
/// A model of the application's endpoint as JSON, with the names of OpenCode's configuration. The SDK does not offer its own way to write
/// one. OpenCode builds some fields with code that a plugin cannot call, so these are refused.
/// </summary>
internal static class BridgeModel
{
    private static readonly string[] Secrets = ["baseURL", "headers", "apiKey", "authToken", "accessToken", "gatewayApiKey"];

    /// <summary>The first field that is set and that the bridge cannot carry over.</summary>
    public static string? FindUnsupported(ConfigModel model) => model switch
    {
        { Type: not null } => nameof(model.Type),
        { ReleaseDate: not null } => nameof(model.ReleaseDate),
        { Package: not null } => nameof(model.Package),
        { Realtime: not null } => nameof(model.Realtime),
        { Settings.Compaction: not null } => $"{nameof(model.Settings)}.{nameof(model.Settings.Compaction)}",
        { Settings.Cache: not null } => $"{nameof(model.Settings)}.{nameof(model.Settings.Cache)}",
        { Settings.Encoding: not null } => $"{nameof(model.Settings)}.{nameof(model.Settings.Encoding)}",
        { Headers: not null } => nameof(model.Headers), // OpenCode's API shows them, and one of them can be a key.
        { Disabled: not null } => nameof(model.Disabled),
        { Capabilities.Reasoning: not null } => $"{nameof(model.Capabilities)}.{nameof(model.Capabilities.Reasoning)}",
        { Capabilities.Freeform: not null } => $"{nameof(model.Capabilities)}.{nameof(model.Capabilities.Freeform)}",
        { Cost.Kind: ConfigModelPricingKind.Unknown } => nameof(model.Cost),
        _ when FindSecret(model.Settings?.AdditionalProperties) is { } secret => $"{nameof(model.Settings)}.{secret}",
        _ => (model.Variants ?? []).Select(FindUnsupported).FirstOrDefault(field => field is not null),
    };

    private static string? FindUnsupported(ConfigModelVariants variant) => variant switch
    {
        { Headers: not null } => $"{nameof(ConfigModel.Variants)}.{nameof(variant.Headers)}",
        { Settings.Compaction: not null } => $"{nameof(ConfigModel.Variants)}.{nameof(variant.Settings)}.{nameof(variant.Settings.Compaction)}",
        { Settings.Encoding: not null } => $"{nameof(ConfigModel.Variants)}.{nameof(variant.Settings)}.{nameof(variant.Settings.Encoding)}",
        _ => FindSecret(variant.Settings?.AdditionalProperties) is { } secret ? $"{nameof(ConfigModel.Variants)}.{nameof(variant.Settings)}.{secret}" : null,
    };

    /// <summary>With one of these a request would leave the endpoint, or OpenCode's API would show a key.</summary>
    private static string? FindSecret(IReadOnlyDictionary<string, JsonElement>? settings) =>
        settings is null ? null : Secrets.FirstOrDefault(settings.ContainsKey);

    public static JsonObject ToJson(ConfigModel model) => Object(
        ("modelID", model.ModelId),
        ("name", model.Name),
        ("family", model.Family),
        ("compatibility", model.Compatibility is { } compatibility ? Compatibility(compatibility) : null),
        ("settings", Fields(model.Settings?.AdditionalProperties)),
        ("body", Fields(model.Body)),
        ("variants", model.Variants is { } variants ? new JsonArray([.. variants.Select(Variant)]) : null),
        ("capabilities", model.Capabilities is { } capabilities
            ? Object(("tools", capabilities.Tools), ("input", Strings(capabilities.Input)), ("output", Strings(capabilities.Output)), ("temperature", capabilities.Temperature))
            : null),
        ("cost", model.Cost is { } cost ? new JsonArray([.. Tiers(cost).Select(Cost)]) : null),
        ("limit", model.Limit is { } limit ? Object(("context", limit.Context), ("input", limit.Input), ("output", limit.Output)) : null));

    private static JsonObject Compatibility(ModelCompatibility compatibility) => Object(
        ("reasoningField", compatibility.ReasoningField?.Value),
        ("requireReasoning", compatibility.RequireReasoning),
        ("maxTokensField", compatibility.MaxTokensField?.Value),
        ("requireFinishReason", compatibility.RequireFinishReason),
        ("requireAssistantAfterTool", compatibility.RequireAssistantAfterTool),
        ("supportsPromptCacheKey", compatibility.SupportsPromptCacheKey),
        ("streamUsage", compatibility.StreamUsage),
        ("cacheFormat", compatibility.CacheFormat?.Value),
        ("requireSignature", compatibility.RequireSignature),
        ("supportsThinkingBlockBinding", compatibility.SupportsThinkingBlockBinding),
        ("supportsEffortUpdates", compatibility.SupportsEffortUpdates),
        ("supportsSystemUpdates", compatibility.SupportsSystemUpdates),
        ("mediaInput", compatibility.MediaInput?.Value));

    private static IReadOnlyList<ConfigModelCost> Tiers(ConfigModelPricing pricing) =>
        pricing.Kind == ConfigModelPricingKind.ConfigModelCost ? [pricing.ConfigModelCost] : pricing.ConfigModelCostList;

    private static JsonNode Cost(ConfigModelCost cost) => Object(
        ("tier", cost.Tier is { } tier ? Object(("type", tier.Type), ("size", tier.Size)) : null),
        ("input", cost.Input),
        ("output", cost.Output),
        ("cache", cost.Cache is { } cache ? Object(("read", cache.Read), ("write", cache.Write)) : null));

    /// <summary>Leaves out what is not set, so that the plugin uses OpenCode's default.</summary>
    private static JsonObject Object(params (string Name, JsonNode? Value)[] fields) =>
        new(fields.Where(field => field.Value is not null).Select(field => KeyValuePair.Create(field.Name, field.Value)));

    private static JsonArray? Strings(IReadOnlyList<string>? values) => values is null ? null : [.. values.Select(value => (JsonNode)value)];

    private static JsonNode Variant(ConfigModelVariants variant) =>
        Object(("id", variant.Id), ("settings", Fields(variant.Settings?.AdditionalProperties)), ("body", Fields(variant.Body)));

    private static JsonObject? Fields(IReadOnlyDictionary<string, JsonElement>? fields) =>
        fields is null or { Count: 0 } ? null : new JsonObject(fields.Select(field => KeyValuePair.Create(field.Key, JsonNode.Parse(field.Value.GetRawText()))));
}
