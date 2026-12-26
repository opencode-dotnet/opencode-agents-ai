using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Tools;
using OpenCode.Agents.AI.Turns;

namespace OpenCode.Agents.AI.Runs;

/// <summary>What the caller wants for one run only, beside what the agent has. Unused are the options that are set and have no effect here.</summary>
internal sealed record RunSettings(IReadOnlyList<AIFunction> Functions, string? Instructions, ChatResponseFormatJson? Format, IReadOnlyList<string> Unused)
{
    /// <summary>Whether the caller would like to fetch the answer later.</summary>
    public bool InBackground { get; private init; }

    /// <summary>The run whose answer the caller fetches.</summary>
    public RunPrompt? Fetches { get; private init; }

    public bool IsEmpty => Functions.Count == 0 && Instructions is null && Format is null;

    /// <exception cref="NotSupportedException">There is a continuation token of another agent, or a tool that runs at the model's provider.</exception>
    /// <exception cref="InvalidOperationException">The options name another conversation than the session.</exception>
    public static RunSettings From(AgentRunOptions? options, string? sessionId)
    {
        var chat = (options as ChatClientAgentRunOptions)?.ChatOptions;
#pragma warning disable MEAI001 // MAF marks its continuation tokens as experimental.
        var token = options?.ContinuationToken ?? chat?.ContinuationToken;
#pragma warning restore MEAI001

        if (chat?.ConversationId is { Length: > 0 } conversation && conversation != sessionId)
        {
            throw new InvalidOperationException($"The run options name the conversation '{conversation}', but the run has another session. Pass the session that CreateSessionAsync(\"{conversation}\") gives.");
        }

        return new RunSettings(
            [.. (chat?.Tools ?? []).Select(ToFunction)],
            chat?.Instructions?.Trim() is { Length: > 0 } instructions ? instructions : null,
            (options?.ResponseFormat ?? chat?.ResponseFormat) as ChatResponseFormatJson,
            [.. FindUnused((options as ChatClientAgentRunOptions)?.ChatClientFactory, chat ?? new ChatOptions())])
        {
            InBackground = (options?.AllowBackgroundResponses ?? chat?.AllowBackgroundResponses) is true,
            Fetches = token is null ? null : BackgroundToken.Read(token),
        };
    }

    /// <summary>The agent's instructions, followed by those of the run. They name the functions without what OpenCode puts before each name.</summary>
    public string? InstructionsAfter(string? own, string sessionId)
    {
        if (Instructions is null) { return own; }
        var names = Functions.Count == 0 ? null : $"The full names of these functions begin with `{AgentTools.ConnectionName(sessionId)}`: {string.Join(", ", Functions.Select(function => function.Name))}.";
        return string.Join('\n', new[] { own, Instructions, names }.Where(text => !string.IsNullOrEmpty(text)));
    }

    private static AIFunction ToFunction(AITool tool) => tool switch
    {
        AIFunction function => function,
        AIFunctionDeclaration declaration => new CallerFunction(declaration),
        _ => throw new NotSupportedException($"An OpenCode agent cannot use the tool '{tool.Name}' ({tool.GetType().Name}), because such a tool runs at the model's provider. Use OpenCode's own tools, an MCP server or a function."),
    };

    /// <summary>Every handover sets <see cref="ChatOptions.AllowMultipleToolCalls"/>, so that one is not here.</summary>
    private static IEnumerable<string> FindUnused(Func<IChatClient, IChatClient>? factory, ChatOptions chat) =>
        new (string Name, bool IsSet)[]
        {
            (nameof(ChatClientAgentRunOptions.ChatClientFactory), factory is not null),
            (nameof(chat.ModelId), chat.ModelId is not null),
            (nameof(chat.Reasoning), chat.Reasoning is not null),
            (nameof(chat.Temperature), chat.Temperature is not null),
            (nameof(chat.TopP), chat.TopP is not null),
            (nameof(chat.TopK), chat.TopK is not null),
            (nameof(chat.MaxOutputTokens), chat.MaxOutputTokens is not null),
            (nameof(chat.FrequencyPenalty), chat.FrequencyPenalty is not null),
            (nameof(chat.PresencePenalty), chat.PresencePenalty is not null),
            (nameof(chat.Seed), chat.Seed is not null),
            (nameof(chat.StopSequences), chat.StopSequences is { Count: > 0 }),
            (nameof(chat.ToolMode), chat.ToolMode is not (null or AutoChatToolMode)),
            (nameof(chat.RawRepresentationFactory), chat.RawRepresentationFactory is not null),
        }.Where(option => option.IsSet).Select(option => option.Name);
}
