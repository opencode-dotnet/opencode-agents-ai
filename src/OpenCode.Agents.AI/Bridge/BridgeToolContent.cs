using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A text or a file of a result. The SDK's own types cannot be serialized outside the SDK.</summary>
internal sealed record BridgeToolContent(string Type, string? Text = null, string? Uri = null, string? Mime = null, string? Name = null)
{
    public static BridgeToolContent From(IToolContent content) => content switch
    {
        ToolTextContent text => new(text.Type, Text: text.Text),
        ToolFileContent file => new(file.Type, Uri: file.Uri, Mime: file.Mime, Name: file.Name),
        _ => throw new NotSupportedException($"A tool's result cannot have a '{content.GetType().Name}'."),
    };

    public IToolContent ToSdk() => (Type, Text, Uri, Mime) switch
    {
        ("text", { } text, _, _) => new ToolTextContent { Text = text },
        ("file", _, { } uri, { } mime) => new ToolFileContent { Uri = uri, Mime = mime, Name = Name },
        _ => throw new NotSupportedException($"This package does not know the content '{Type}' of a tool's result."),
    };
}
