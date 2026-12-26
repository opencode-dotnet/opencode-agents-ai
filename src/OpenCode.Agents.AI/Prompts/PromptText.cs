using System.Globalization;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Prompts;

/// <summary>Maps the messages of a caller to the text of an OpenCode prompt, which has no authors.</summary>
internal static class PromptText
{
    /// <summary>How much an agent gets of the input or the result of another one's tool. It can read the files itself.</summary>
    private const int Most = 500;

    /// <summary>
    /// A message without an author, or of the agent itself, is its text. One of another author begins with the name, and has the work of that agent,
    /// too. A result whose call is not there answers a call of an earlier run.
    /// </summary>
    public static IEnumerable<string> Of(IReadOnlyList<ChatMessage> messages, string agentName)
    {
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var call in messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>()) { names[call.CallId] = call.Name; }
        return messages.SelectMany(message => Lines(message, message.AuthorName is { Length: > 0 } author && author != agentName ? author : null, names));
    }

    private static IEnumerable<string> Lines(ChatMessage message, string? author, Dictionary<string, string> names)
    {
        var results = message.Contents.OfType<FunctionResultContent>().Where(result => author is not null || !names.ContainsKey(result.CallId)).ToArray();
        if (author is null && (results.Length == 0 || message.Text.Length != 0)) { yield return message.Text; }
        if (author is not null && message.Text.Trim() is { Length: > 0 } text) { yield return $"[{author}] {text}"; }
        foreach (var call in author is null ? [] : message.Contents.OfType<FunctionCallContent>())
        {
            yield return $"[{author} used {call.Name}] {Cut(string.Join(", ", (call.Arguments ?? new Dictionary<string, object?>(StringComparer.Ordinal)).Select(item => $"{item.Key}: {item.Value}")))}";
        }

        foreach (var result in results)
        {
            var written = FunctionResult.Text(result.Result, AIJsonUtilities.DefaultOptions);
            // Without its call it is the caller's own, and the model finds it nowhere else.
            yield return names.TryGetValue(result.CallId, out var name) ? $"[Result of {name}] {Cut(written)}" : $"[Result of {result.CallId}] {written}";
        }
    }

    private static string Cut(string text)
    {
        if (text.Length <= Most) { return text; }
        var end = char.IsHighSurrogate(text[Most - 1]) ? Most - 1 : Most;
        return $"{text[..end]}… [cut here, {(text.Length - end).ToString(CultureInfo.InvariantCulture)} more characters]";
    }
}
