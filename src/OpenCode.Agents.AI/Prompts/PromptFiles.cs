using Microsoft.Extensions.AI;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Prompts;

/// <summary>Maps the attachments of a caller's messages to the files of an OpenCode prompt.</summary>
internal static class PromptFiles
{
    /// <summary>
    /// Returns one file for each attachment, or null when there is none. Content that records an agent's work, such as a
    /// tool call, is not an attachment and is not sent.
    /// </summary>
    /// <exception cref="NotSupportedException">An attachment is a URI other than <c>file:</c>, <c>data:</c> or <c>media:</c>, or a hosted file or vector store.</exception>
    public static IReadOnlyList<PromptInputFileAttachment>? From(IEnumerable<ChatMessage> messages)
    {
        var files = messages.SelectMany(message => message.Contents).Select(ToFile).OfType<PromptInputFileAttachment>().ToArray();
        return files.Length == 0 ? null : files;
    }

    private static PromptInputFileAttachment? ToFile(AIContent content) => content switch
    {
        DataContent data => new() { Uri = data.Uri, Name = data.Name },
        UriContent { Uri.Scheme: "file" or "data" or "media" } link => new() { Uri = link.Uri.AbsoluteUri },
        UriContent or HostedFileContent or HostedVectorStoreContent => throw new NotSupportedException(
            $"This agent sends {nameof(DataContent)} and 'file:', 'data:' or 'media:' URIs, not this {content.GetType().Name}: OpenCode's prompt API takes no web link and no hosted file. Send the bytes as {nameof(DataContent)}, or a 'file:' URI that the OpenCode server can read."),
        _ => null,
    };
}
