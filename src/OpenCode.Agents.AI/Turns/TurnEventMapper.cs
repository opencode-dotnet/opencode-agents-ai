using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal sealed class TurnEventMapper(string agentId, string promptId, Func<string, string>? displayName = null)
{
    /// <summary>What a model step cost, in dollars; the update with its token usage carries it into the step's message.</summary>
    internal const string CostKey = "Cost";

    /// <summary>The images and files that a tool returned beside its text; the result's own properties have them.</summary>
    private const string FilesKey = "Files";

    private readonly Dictionary<(string MessageId, string CallId), string> _toolNames = [];
    private readonly Dictionary<(string MessageId, string CallId), string> _openCalls = [];
    /// <summary>The pieces of each text as the events brought them, so that a long answer is not copied, or the complete text once it is there.</summary>
    private readonly Dictionary<(bool Reasoning, string MessageId, long Ordinal), List<string>> _emitted = [];
    private readonly HashSet<(bool Reasoning, string MessageId, long Ordinal)> _completed = [];
    private readonly HashSet<(bool Reasoning, string MessageId, long Ordinal)> _streamable = [];
    private readonly HashSet<(string MessageId, string CallId)> _calls = [];
    private readonly HashSet<(string MessageId, string CallId)> _results = [];
    private readonly HashSet<string> _usage = [with(StringComparer.Ordinal)];
    private readonly HashSet<string> _finished = [with(StringComparer.Ordinal)];
    private bool _recovering;

    /// <summary>The name of the agent, so that another agent knows who said this.</summary>
    public string? AuthorName { get; init; }

    public void BeginRecovery()
    {
        _recovering = true;
        _streamable.Clear();
    }

    public AgentResponseUpdate Map(IEvent current)
    {
        var origin = EventOrigin.Of(current);
        var update = Update(Content(current) ?? new AIContent(), current, origin.MessageId, origin.Created);
        update.FinishReason = current switch
        {
            SessionStepEnded { Data: var data } => Reason(data.AssistantMessageId, data.Finish.Value),
            // The event names only a filtered answer. OpenCode stores "error" for every other failed step.
            SessionStepFailed { Data: var data } => Reason(data.AssistantMessageId, data.Finish ?? SessionStepEndedDataFinish.Values.Error),
            _ => null,
        };
        return update;
    }

    public IReadOnlyList<AgentResponseUpdate> Reconcile(IReadOnlyList<ISessionMessageInfo> messages)
    {
        var updates = new List<AgentResponseUpdate>();
        var assistants = messages.OfType<SessionMessageAssistant>().ToArray();
        var last = assistants.LastOrDefault(assistant => assistant.Finish is not null);
        foreach (var assistant in assistants)
        {
            long textOrdinal = 0;
            long reasoningOrdinal = 0;
            foreach (var part in assistant.Content)
            {
                switch (part)
                {
                    case SessionMessageAssistantText text:
                        Add(Full((false, assistant.Id, textOrdinal++), text.Text), text);
                        break;
                    case SessionMessageAssistantReasoning reasoning:
                        Add(Full((true, assistant.Id, reasoningOrdinal++), reasoning.Text), reasoning);
                        break;
                    case SessionMessageAssistantTool tool:
                        foreach (var content in StoredTool((assistant.Id, tool.Id), tool)) { Add(content, tool); }
                        break;
                }
            }
            if (assistant.Finish is { } finish)
            {
                var usage = assistant.Tokens is { } tokens ? Usage(assistant.Id, tokens, assistant.Cost) : null;
                var reason = Reason(assistant.Id, finish.Value);
                // The response may already have the reason of a later step.
                if (!ReferenceEquals(assistant, last)) { reason = null; }
                Add(usage ?? (reason is null ? null : new AIContent()), assistant, reason);
            }

            void Add(AIContent? content, object raw, ChatFinishReason? reason = null)
            {
                if (content is null) { return; }
                var update = Update(content, raw, assistant.Id, assistant.Time.Created);
                update.FinishReason = reason;
                updates.Add(update);
            }
        }
        return updates;
    }

    public IReadOnlyList<AgentResponseUpdate> CloseOpenCalls()
    {
        var updates = _openCalls.Select(call => Update(
            new FunctionResultContent(call.Key.CallId, $"Tool execution interrupted: {call.Value}"),
            raw: null, call.Key.MessageId, created: null)).ToArray();
        _openCalls.Clear();
        return updates;
    }

    /// <summary>What the event adds to the response, or null when it adds nothing or the response already has it.</summary>
    private AIContent? Content(IEvent current)
    {
        switch (current)
        {
            case SessionTextStarted { Data: var data }:
                Authorize((false, data.AssistantMessageId, data.Ordinal));
                return null;
            case SessionReasoningStarted { Data: var data }:
                Authorize((true, data.AssistantMessageId, data.Ordinal));
                return null;
            case SessionTextDelta { Data: var data }:
                return Delta((false, data.AssistantMessageId, data.Ordinal), data.Delta);
            case SessionReasoningDelta { Data: var data }:
                return Delta((true, data.AssistantMessageId, data.Ordinal), data.Delta);
            case SessionTextEnded { Data: var data }:
                return Full((false, data.AssistantMessageId, data.Ordinal), data.Text);
            case SessionReasoningEnded { Data: var data }:
                return Full((true, data.AssistantMessageId, data.Ordinal), data.Text);
            case SessionToolInputStarted { Data: var data }:
                _toolNames[(data.AssistantMessageId, data.Id)] = Display(data.Name);
                return null;
            case SessionToolCalled { Data: var data }:
                return Call((data.AssistantMessageId, data.Id), data.Input);
            case SessionToolSuccess { Data: var data }:
                return Result((data.AssistantMessageId, data.Id), ToolText(data.Content), data.Content);
            case SessionToolFailed { Data: var data }:
                return Result((data.AssistantMessageId, data.Id), data.Error.Message, data.Content);
            case SessionStepEnded { Data: var data }:
                return Usage(data.AssistantMessageId, data.Tokens, data.Cost);
            case SessionStepFailed { Data: { Tokens: { } tokens } data }:
                // The model had answered, and then a tool failed or a permission was refused.
                return Usage(data.AssistantMessageId, tokens, data.Cost);
            default:
                return null;
        }
    }

    private void Authorize((bool Reasoning, string MessageId, long Ordinal) key)
    {
        if (!_completed.Contains(key)) { _streamable.Add(key); }
    }

    private AIContent? Delta((bool Reasoning, string MessageId, long Ordinal) key, string delta)
    {
        if (_recovering && !_streamable.Contains(key)) { return null; }
        Emitted(key).Add(delta);
        return key.Reasoning ? new TextReasoningContent(delta) : new TextContent(delta);
    }

    private AIContent? Full((bool Reasoning, string MessageId, long Ordinal) key, string full)
    {
        _completed.Add(key);
        _streamable.Remove(key);
        var emitted = Emitted(key);
        var length = 0;
        foreach (var piece in emitted)
        {
            if (string.CompareOrdinal(full, length, piece, 0, piece.Length) != 0) { return null; }
            length += piece.Length;
        }

        // The complete text stands for its pieces, so a run that goes on for hours does not keep them.
        _emitted[key] = [full];
        if (length == full.Length) { return null; }
        var rest = full[length..];
        return key.Reasoning ? new TextReasoningContent(rest) : new TextContent(rest);
    }

    private List<string> Emitted((bool Reasoning, string MessageId, long Ordinal) key)
    {
        if (!_emitted.TryGetValue(key, out var emitted)) { _emitted[key] = emitted = []; }
        return emitted;
    }

    private IEnumerable<AIContent?> StoredTool((string MessageId, string CallId) key, SessionMessageAssistantTool tool)
    {
        _toolNames[key] = Display(tool.Name);
        switch (tool.State)
        {
            case SessionMessageToolStateRunning running:
                yield return Call(key, running.Input);
                break;
            case SessionMessageToolStateCompleted completed:
                yield return Call(key, completed.Input);
                yield return Result(key, ToolText(completed.Content), completed.Content);
                break;
            case SessionMessageToolStateError error:
                // A tool that failed while its input streamed never ran, so no call was ever made.
                if (tool.Time.Ran is not null) { yield return Call(key, error.Input); }
                yield return Result(key, error.Error.Message, error.Content);
                break;
        }
    }

    private FunctionCallContent? Call((string MessageId, string CallId) key, IReadOnlyDictionary<string, JsonElement> input)
    {
        if (!_calls.Add(key)) { return null; }
        var name = _toolNames.TryGetValue(key, out var startedName) ? startedName : "tool";
        _openCalls[key] = name;
        return new FunctionCallContent(key.CallId, name,
            input.ToDictionary(item => item.Key, item => (object?)item.Value, StringComparer.Ordinal));
    }

    private FunctionResultContent? Result((string MessageId, string CallId) key, string result, IReadOnlyList<IToolContent>? content)
    {
        if (!_results.Add(key)) { return null; }
        _openCalls.Remove(key);
        var files = (content ?? []).OfType<ToolFileContent>().Select(ToolFile).OfType<AIContent>().ToArray();
        return new FunctionResultContent(key.CallId, result)
        {
            AdditionalProperties = files.Length > 0 ? new() { [FilesKey] = files } : null,
        };
    }

    private string Display(string name) => displayName?.Invoke(name) ?? name;

    /// <summary>
    /// Returns null for a file without a valid media type, and for an address that is neither base64 data nor an absolute URI: a
    /// plugin's tool can give any text there. The original of the result has every file.
    /// </summary>
    private static AIContent? ToolFile(ToolFileContent file)
    {
        if (!MediaTypeHeaderValue.TryParse(file.Mime, out _)) { return null; }
        if (file.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return IsBase64Data(file.Uri.AsSpan("data:".Length)) ? new DataContent(file.Uri, file.Mime) { Name = file.Name } : null;
        }

        // Without its scheme it is a path, which counts as absolute on some systems only.
        return Uri.TryCreate(file.Uri, UriKind.Absolute, out var address) && file.Uri.StartsWith(address.Scheme + ":", StringComparison.OrdinalIgnoreCase)
            ? new UriContent(address, file.Mime)
            : null;
    }

    /// <summary>Whether the data URI has valid base64. <see cref="DataContent"/> throws when it is not valid.</summary>
    private static bool IsBase64Data(ReadOnlySpan<char> data)
    {
        const string encoding = ";base64";
        var comma = data.IndexOf(',');
        if (comma < 0 || !data[..comma].EndsWith(encoding, StringComparison.OrdinalIgnoreCase)) { return false; }
        var type = data[..(comma - encoding.Length)];
        if (!type.IsEmpty && !MediaTypeHeaderValue.TryParse(type.ToString(), out _)) { return false; }
        var text = data[(comma + 1)..];
        var digits = text.TrimEnd('=');
        if (text.Length % 4 != 0 || text.Length - digits.Length > 2) { return false; }
        foreach (var digit in digits)
        {
            if (digit is not ((>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '+' or '/')) { return false; }
        }

        return true;
    }

    private static string ToolText(IReadOnlyList<IToolContent> content) => string.Join('\n', content.OfType<ToolTextContent>().Select(item => item.Text));

    /// <summary>OpenCode counts cached input and reasoning beside the input and the output; here they are part of them.</summary>
    private UsageContent? Usage(string messageId, TokenUsageInfo tokens, double? cost)
    {
        if (!_usage.Add(messageId)) { return null; }
        var input = Count(tokens.Input + tokens.Cache.Read + tokens.Cache.Write);
        var output = Count(tokens.Output + tokens.Reasoning);
        return new UsageContent(new UsageDetails
        {
            InputTokenCount = input,
            OutputTokenCount = output,
            TotalTokenCount = input + output,
            ReasoningTokenCount = Count(tokens.Reasoning),
            CachedInputTokenCount = Count(tokens.Cache.Read),
            AdditionalCounts = new() { ["CacheWriteTokens"] = Count(tokens.Cache.Write) },
        })
        {
            AdditionalProperties = cost is { } dollars ? new() { [CostKey] = dollars } : null,
        };
    }

    /// <summary>
    /// Why a model step ended, once for each step: MAF keeps the last reason that it sees, so a step that comes again must not
    /// bring its reason again. Two of OpenCode's words are spelled differently in the framework.
    /// </summary>
    private ChatFinishReason? Reason(string messageId, string finish)
    {
        if (!_finished.Add(messageId) || string.IsNullOrWhiteSpace(finish)) { return null; }
        return finish switch
        {
            SessionStepEndedDataFinish.Values.ToolCalls => ChatFinishReason.ToolCalls,
            SessionStepEndedDataFinish.Values.ContentFilter => ChatFinishReason.ContentFilter,
            _ => new ChatFinishReason(finish),
        };
    }

    private static long Count(double tokens) => (long)Math.Round(tokens, MidpointRounding.AwayFromZero);

    private AgentResponseUpdate Update(AIContent content, object? raw, string? messageId, double? created)
    {
        content.RawRepresentation = raw;
        return new(content is FunctionResultContent ? ChatRole.Tool : ChatRole.Assistant, [content])
        {
            AgentId = agentId,
            AuthorName = AuthorName,
            ResponseId = promptId,
            MessageId = messageId,
            CreatedAt = created is { } time ? DateTimeOffset.FromUnixTimeMilliseconds((long)time) : null,
            AdditionalProperties = content is UsageContent ? content.AdditionalProperties?.Clone() : null,
        };
    }
}
