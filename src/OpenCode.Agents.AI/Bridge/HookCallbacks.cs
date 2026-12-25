using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>Runs the application's hooks for what the bridge asks, and gives its own model endpoints their address and key.</summary>
/// <param name="hooks">The application's hooks.</param>
/// <param name="providers">The application's own model endpoints.</param>
/// <param name="displayName">Gives the application's own name of a function for the one that OpenCode uses. Refuses something else that has a function's name.</param>
/// <param name="offeredName">Gives the name that OpenCode uses for the application's own name of a function.</param>
/// <param name="isAnswer">Whether this is the package's own function that takes the run's answer. The application's hooks are not asked about it.</param>
/// <param name="displayNameAfter">The same as <paramref name="displayName"/> for a call that is over, and whether it failed.</param>
/// <param name="answerRequest">What the package adds to the run's prompt when the answer has a form, and the ID of that prompt. The application's hook does not see it.</param>
internal sealed class HookCallbacks(OpenCodeHooks hooks, IReadOnlyDictionary<string, OpenCodeProvider> providers, Func<string, string> displayName, Func<string, string> offeredName, Func<string, bool>? isAnswer = null, Func<string, bool, string>? displayNameAfter = null, (string PromptId, string Text)? answerRequest = null)
{
    /// <summary>The bridge asks only for the hooks that the application has set, and for an endpoint's address and key.</summary>
    public IReadOnlyList<string> Names { get; } =
    [
        .. hooks.OnToolExecuteBefore is null ? Array.Empty<string>() : [BridgeProtocol.ToolExecuteBefore],
        .. hooks.OnToolExecuteAfter is null ? Array.Empty<string>() : [BridgeProtocol.ToolExecuteAfter],
        .. hooks.OnPermissionEvaluate is null ? Array.Empty<string>() : [BridgeProtocol.PermissionEvaluate],
        .. hooks.OnSessionModelRequest is null && providers.Count == 0 ? Array.Empty<string>() : [BridgeProtocol.SessionModelRequest],
        .. hooks.OnSessionPrompt is null ? Array.Empty<string>() : [BridgeProtocol.SessionPrompt],
        .. hooks.OnSessionContext is null ? Array.Empty<string>() : [BridgeProtocol.SessionContext],
        .. hooks.OnSessionRetry is null ? Array.Empty<string>() : [BridgeProtocol.SessionRetry],
        .. IdleOf(hooks) is null ? Array.Empty<string>() : [BridgeProtocol.SessionIdle],
        .. StepOf(hooks) is null ? Array.Empty<string>() : [BridgeProtocol.SessionStep],
    ];

    /// <summary>Returns what the hook changed. Its exception is the caller's to handle.</summary>
    public Task<HookAnswer> AskAsync(BridgeHook hook, CancellationToken token) => hook.Name switch
    {
        // The bridge sends an object.
        BridgeProtocol.ToolExecuteBefore => AskBeforeAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeToolCall)!, token),
        BridgeProtocol.ToolExecuteAfter => AskAfterAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeToolCall)!, token),
        BridgeProtocol.PermissionEvaluate => AskPermissionAsync(hook.Content.Deserialize(BridgeJson.Default.BridgePermission)!, token),
        BridgeProtocol.SessionModelRequest => AskModelRequestAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeModelRequest)!, token),
        BridgeProtocol.SessionPrompt => AskPromptAsync(hook.Content.Deserialize(BridgeJson.Default.BridgePrompt)!, token),
        BridgeProtocol.SessionContext => AskContextAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeContext)!, token),
        BridgeProtocol.SessionRetry => AskRetryAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeRetry)!, token),
        BridgeProtocol.SessionIdle => AskIdleAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeIdle)!, token),
        BridgeProtocol.SessionStep => AskStepAsync(hook.Content.Deserialize(BridgeJson.Default.BridgeStep)!, token),
        _ => throw new InvalidOperationException($"The bridge asks for the hook '{hook.Name}', which this package does not know."),
    };

#pragma warning disable OPENCODE001 // This package marks these hooks as experimental, because OpenCode does.
    private static Func<SessionIdleHook, CancellationToken, ValueTask>? IdleOf(OpenCodeHooks hooks) => hooks.OnSessionIdle;
    private static Func<SessionStepHook, CancellationToken, ValueTask>? StepOf(OpenCodeHooks hooks) => hooks.OnSessionStep;
#pragma warning restore OPENCODE001

    /// <summary>Also a callback that blocks its thread does not hold up the end of the run.</summary>
    private static Task RunAsync<THook>(Func<THook, CancellationToken, ValueTask>? callback, THook hook, CancellationToken token) =>
        Task.Run(async () => await callback!(hook, token).ConfigureAwait(false), token).WaitAsync(token); // Only a hook that is set is registered.

    private async Task<HookAnswer> AskBeforeAsync(BridgeToolCall sent, CancellationToken token)
    {
        if (isAnswer?.Invoke(sent.Tool) is true) { return new HookAnswer { Tool = sent.Tool, Input = sent.Input }; }
        var shown = displayName(sent.Tool);
        var call = new ToolExecuteBeforeHook
        {
            Tool = shown,
            Input = sent.Input,
            CodeMode = sent.CodeMode,
            SessionId = sent.SessionId,
            Agent = sent.Agent,
            MessageId = sent.MessageId,
            Id = sent.Id,
        };
        await RunAsync(hooks.OnToolExecuteBefore, call, token).ConfigureAwait(false);
        if (call.Input.ValueKind == JsonValueKind.Undefined) { throw new InvalidOperationException($"The hook set '{nameof(call.Input)}' to a {nameof(JsonElement)} without a value."); }
        return new HookAnswer { Tool = call.Tool == shown ? sent.Tool : offeredName(call.Tool), Input = call.Input };
    }

    private async Task<HookAnswer> AskAfterAsync(BridgeToolCall sent, CancellationToken token)
    {
        if (isAnswer?.Invoke(sent.Tool) is true) { return new HookAnswer(); }
        var result = sent.Result is { } given ? new ToolExecuteAfterResult { Content = [.. given.Content.Select(part => part.ToSdk())], Output = given.Output, Metadata = given.Metadata } : null;
        var call = new ToolExecuteAfterHook
        {
            Tool = displayNameAfter?.Invoke(sent.Tool, sent.Error is not null) ?? displayName(sent.Tool),
            Input = sent.Input,
            Result = result,
            Error = sent.Error,
            CodeMode = sent.CodeMode,
            SessionId = sent.SessionId,
            Agent = sent.Agent,
            MessageId = sent.MessageId,
            Id = sent.Id,
        };
        await RunAsync(hooks.OnToolExecuteAfter, call, token).ConfigureAwait(false);
        if ((call.Result is null) != (result is null) || (call.Error is null) != (sent.Error is null))
        {
            throw new InvalidOperationException($"The hook set or removed '{nameof(call.Result)}' or '{nameof(call.Error)}'. It can only replace the one that is there.");
        }

        // An unchanged result stays as OpenCode has it.
        return new HookAnswer
        {
            Result = call.Result is { } changed && !ReferenceEquals(changed, result) ? new BridgeToolResult([.. changed.Content.Select(BridgeToolContent.From)], changed.Output, changed.Metadata) : null,
            Error = ReferenceEquals(call.Error, sent.Error) ? null : call.Error,
        };
    }

    private async Task<HookAnswer> AskPermissionAsync(BridgePermission sent, CancellationToken token)
    {
        if (isAnswer?.Invoke(sent.Action) is true) { return new HookAnswer { Effect = sent.Effect, Message = sent.Message }; }
        var permission = new PermissionEvaluateHook
        {
            Action = displayName(sent.Action),
            Resources = sent.Resources,
            Effect = sent.Effect,
            Message = sent.Message,
            Metadata = sent.Metadata,
            Source = sent.Source,
            SessionId = sent.SessionId,
            Agent = sent.Agent,
        };
        await RunAsync(hooks.OnPermissionEvaluate, permission, token).ConfigureAwait(false);
        // Without a value, what the rules allow would stay allowed. OpenCode takes a word that it does not know for "ask", or for no "deny".
        if (!permission.Effect.IsKnown) { throw new InvalidOperationException($"The hook set '{nameof(permission.Effect)}' to '{permission.Effect.Value}', which is neither 'allow' nor 'ask' nor 'deny'."); }
        return new HookAnswer { Effect = permission.Effect.Value, Message = permission.Message };
    }

    private async Task<HookAnswer> AskModelRequestAsync(BridgeModelRequest sent, CancellationToken token)
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var header in sent.Headers) { headers[header.Key] = header.Value; }
        var request = new SessionModelRequestHook
        {
            SessionId = sent.SessionId,
            Agent = sent.Agent,
            Model = sent.Model,
            Kind = sent.Kind,
            BaseUrl = sent.BaseUrl is { } address ? new Uri(address, UriKind.RelativeOrAbsolute) : null,
            Headers = headers,
        };
        if (providers.TryGetValue(sent.Model.ProviderId, out var provider))
        {
            // The session has moved to a directory that has a provider of this ID with a key of its own. That key must not go to the application's endpoint.
            if (!sent.Own) { throw new OpenCodeToolException(BridgeProblem.TakenText("provider", sent.Model.ProviderId)); }
            BridgeProvider.Complete(request, provider);
        }

        var hasAddress = request.BaseUrl is not null;
        if (hooks.OnSessionModelRequest is not null) { await RunAsync(hooks.OnSessionModelRequest, request, token).ConfigureAwait(false); }
        if (hasAddress && request.BaseUrl is null) { throw new InvalidOperationException($"The hook removed '{nameof(request.BaseUrl)}'. OpenCode would send the request to the old address, with these headers."); }
        return new HookAnswer { BaseUrl = request.BaseUrl?.OriginalString, Headers = headers };
    }

    private async Task<HookAnswer> AskPromptAsync(BridgePrompt sent, CancellationToken token)
    {
        // The reminder for the answer is a prompt of the package's own.
        var request = answerRequest is { } own && own.PromptId == sent.MessageId ? own.Text : null;
        if (sent.Text == request) { return new HookAnswer { Prompt = sent }; }
        var added = request is not null && sent.Text.EndsWith("\n" + request, StringComparison.Ordinal) ? "\n" + request : "";
        var prompt = new SessionPromptHook
        {
            SessionId = sent.SessionId,
            MessageId = sent.MessageId,
            Text = sent.Text[..^added.Length],
            Files = sent.Files?.Select(file => file.ToSdk()).ToList(),
            Agents = sent.Agents,
            Skills = sent.Skills,
            Metadata = sent.Metadata,
            Delivery = sent.Delivery,
        };
        await RunAsync(hooks.OnSessionPrompt, prompt, token).ConfigureAwait(false);
        var files = prompt.Files?.Select(BridgePromptFile.From).ToList();
        return new HookAnswer { Prompt = new BridgePrompt(sent.SessionId, sent.MessageId, prompt.Text + added, files, prompt.Agents, prompt.Skills, prompt.Metadata, prompt.Delivery.Value) };
    }

    private async Task<HookAnswer> AskContextAsync(BridgeContext sent, CancellationToken token)
    {
        var context = new SessionContextHook { SessionId = sent.SessionId, Agent = sent.Agent, Model = sent.Model, System = sent.System, Messages = sent.Messages, Tools = sent.Tools, Options = sent.Options };
        // The hook changes the parts in place, so only their text tells which ones.
        var (system, messages, tools, options) = (sent.System.ToJsonString(), sent.Messages.ToJsonString(), sent.Tools.ToJsonString(), sent.Options.ToJsonString());
        await RunAsync(hooks.OnSessionContext, context, token).ConfigureAwait(false);
        return new HookAnswer { Context = new BridgeContextChanges(Changed(sent.System, system), Changed(sent.Messages, messages), Changed(sent.Tools, tools), Changed(sent.Options, options)) };

        static T? Changed<T>(T part, string before) where T : JsonNode => part.ToJsonString() == before ? null : part;
    }

    private async Task<HookAnswer> AskRetryAsync(BridgeRetry sent, CancellationToken token)
    {
        var retry = new SessionRetryHook
        {
            SessionId = sent.SessionId,
            Agent = sent.Agent,
            Model = sent.Model,
            Error = sent.Error,
            Attempt = sent.Attempt,
            Decision = new SessionRetryDecision { Retry = sent.Decision.Retry, Delay = TimeSpan.FromMilliseconds(sent.Decision.Delay) },
        };
        await RunAsync(hooks.OnSessionRetry, retry, token).ConfigureAwait(false);
        return new HookAnswer { Decision = new BridgeRetryDecision(retry.Decision.Retry, retry.Decision.Delay.TotalMilliseconds) };
    }

    private async Task<HookAnswer> AskIdleAsync(BridgeIdle sent, CancellationToken token)
    {
        await RunAsync(IdleOf(hooks), new SessionIdleHook { SessionId = sent.SessionId, Background = sent.Background }, token).ConfigureAwait(false);
        return new HookAnswer();
    }

    private async Task<HookAnswer> AskStepAsync(BridgeStep sent, CancellationToken token)
    {
        var step = new SessionStepHook { SessionId = sent.SessionId, First = sent.First, Messages = [.. sent.Messages] };
        await RunAsync(StepOf(hooks), step, token).ConfigureAwait(false);
        return new HookAnswer { Messages = step.Messages };
    }
}
