using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>A file of a prompt. The SDK's type for its source cannot be read or written outside the SDK.</summary>
internal sealed record BridgePromptFile(string Uri, BridgePromptFileSource? Source, string? Name, string? Description, PromptMention? Mention)
{
    public static BridgePromptFile From(PromptInputFileAttachment file) =>
        new(file.Uri, file.Source is { } source ? new(source.Type, (source as PromptFileSourceUri)?.Uri) : null, file.Name, file.Description, file.Mention);

    public PromptInputFileAttachment ToSdk() => new()
    {
        Uri = Uri,
        Source = Source?.ToSdk(),
        Name = Name,
        Description = Description,
        Mention = Mention,
    };
}
