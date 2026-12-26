using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Tools;

/// <summary>Turns what a function returned into content for OpenCode. The SDK's client-hosted connection carries text and images.</summary>
internal static class FunctionResult
{
#pragma warning disable OPENCODE001 // The SDK marks its client-hosted tools as experimental.
    public static ClientMcpToolResult From(object? result, JsonSerializerOptions options) => new()
    {
        Content = result switch
        {
            AIContent content => [Convert(content)],
            IEnumerable<AIContent> contents => contents.Select(Convert).ToArray(),
            _ => [ClientMcpContent.FromText(Text(result, options))],
        },
    };

    private static ClientMcpContent Convert(AIContent content) => content switch
    {
        TextContent text => ClientMcpContent.FromText(text.Text),
        DataContent image when image.HasTopLevelMediaType("image") => ClientMcpContent.FromImage(image.Base64Data.ToString(), image.MediaType),
        _ => throw new NotSupportedException($"A function of this agent can return text and images to OpenCode, not {content.GetType().Name}."),
    };
#pragma warning restore OPENCODE001

    public static string Text(object? result, JsonSerializerOptions options) => result switch
    {
        null => "",
        string text => text,
        TextContent content => content.Text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString()!, // The kind proves that it is a string.
        JsonElement element => element.GetRawText(),
        _ => JsonSerializer.Serialize(result, options.GetTypeInfo(result.GetType())),
    };
}
