using System.Text.Json;
using Microsoft.Extensions.AI;

namespace OpenCode.Agents.AI.Turns;

#pragma warning disable MEAI001 // The framework marks its continuation tokens as experimental.
/// <summary>The prompt of a run that nobody waits for, as the framework's token. OpenCode keeps everything else.</summary>
internal static class BackgroundToken
{
    public static ResponseContinuationToken For(RunPrompt prompt) =>
        ResponseContinuationToken.FromBytes(JsonSerializer.SerializeToUtf8Bytes(prompt, OpenCodeAgentJsonUtilities.PromptType));

    /// <exception cref="NotSupportedException">Another agent has given the token.</exception>
    public static RunPrompt Read(ResponseContinuationToken token)
    {
        const string message = "This continuation token belongs to another agent. An OpenCode agent goes on only with a token of its own.";
        try
        {
            return JsonSerializer.Deserialize(token.ToBytes().Span, OpenCodeAgentJsonUtilities.PromptType) is { SessionId: not null, Id: not null } prompt ? prompt : throw new NotSupportedException(message);
        }
        catch (JsonException error)
        {
            throw new NotSupportedException(message, error);
        }
    }
}
#pragma warning restore MEAI001
