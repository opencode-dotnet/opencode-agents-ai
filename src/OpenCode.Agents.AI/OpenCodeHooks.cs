using System.Diagnostics.CodeAnalysis;

namespace OpenCode.Agents.AI;

/// <summary>The application's code that OpenCode runs at certain moments of an agent's work, as the hooks of an OpenCode plugin.</summary>
/// <remarks>
/// <para>They run for the session of a run and for its subagents, while the run lasts. They need this package's bridge in the server.</para>
/// <para>
/// When the application is gone, the session stays refused for exactly the things that its hooks were asked about, until it runs there again:
/// tools, prompts, or requests to a model. So give the agent sessions of its own, not one that people also use by hand. A fork of the session has no
/// hooks. When a turn fails, the run also stops its background jobs.
/// </para>
/// <para>
/// They are not asked in other sessions, which the model can create or prompt, in automations, for what a command prints in the background,
/// and after the session was moved to a directory without the bridge; the run then fails, but a request can go out before that. A plugin or a configuration in the project can switch them off.
/// So what the agent must never do belongs into <see cref="OpenCodeAgentOptions.Permissions"/>: OpenCode enforces these rules itself. Neither
/// is a sandbox.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// OnToolExecuteAfter = (call, _) =>
/// {
///     if (call.Result is { } result) { call.Result = Mask(result); }
///     return default;
/// }
/// </code>
/// </example>
public sealed class OpenCodeHooks
{
    /// <summary>Gets or sets the hook before a tool runs. It can change the input, send the call to another tool, or refuse it.</summary>
    /// <remarks>
    /// Throw an <see cref="OpenCodeToolException"/> to refuse the call; the model reads its message. Any other exception refuses the call too,
    /// but the model gets a general text and the agent logs the exception. The call waits as long as the hook takes.
    /// </remarks>
    public Func<ToolExecuteBeforeHook, CancellationToken, ValueTask>? OnToolExecuteBefore { get; set; }

    /// <summary>Gets or sets the hook after a tool ran. It can replace the result or the error before the model and OpenCode's history get it.</summary>
    /// <remarks>
    /// An exception withholds the result: the model reads the message of an <see cref="OpenCodeToolException"/>, or a general text. OpenCode
    /// also writes the output of a shell command to a file on the server, which this hook does not change. What a command prints in the
    /// background comes to the model as a message, not as a result, and this hook does not get it. A slow command goes to the background by
    /// itself, so to hide what commands print, do not allow <c>shell</c>.
    /// </remarks>
    public Func<ToolExecuteAfterHook, CancellationToken, ValueTask>? OnToolExecuteAfter { get; set; }

    /// <summary>Gets or sets the hook that decides a permission. OpenCode does not ask it when a rule of its configuration denies the action.</summary>
    /// <remarks>An exception denies the action: the model reads the message of an <see cref="OpenCodeToolException"/>, or a general text.</remarks>
    public Func<PermissionEvaluateHook, CancellationToken, ValueTask>? OnPermissionEvaluate { get; set; }

    /// <summary>Gets or sets the hook before each request to a model. It can change the address and the headers, for example for a token that changes.</summary>
    /// <remarks>
    /// It runs for every model that the session and its subagents use. Look at <see cref="SessionModelRequestHook.Model"/> first: otherwise
    /// a token also goes to another provider. An exception stops the request, and the run fails.
    /// </remarks>
    public Func<SessionModelRequestHook, CancellationToken, ValueTask>? OnSessionModelRequest { get; set; }

    /// <summary>Gets or sets the hook before a session takes a prompt. It can change the prompt or refuse it, before OpenCode stores it.</summary>
    /// <remarks>
    /// It is asked about the run's own prompt, about each one that the model writes for a subagent, and about those of other clients in these
    /// sessions. An exception refuses the prompt: the run fails with the message of an <see cref="OpenCodeToolException"/>, or with a general text.
    /// </remarks>
    public Func<SessionPromptHook, CancellationToken, ValueTask>? OnSessionPrompt { get; set; }

    /// <summary>Gets or sets the hook before each step of the agent that gets everything the model is about to read. It can change it for this one request.</summary>
    /// <remarks>
    /// <para>
    /// OpenCode stores nothing of the change. The next step has the original again, and so have the requests that compact the conversation or write its
    /// title, for which this hook is not asked. To keep a secret out for good, take it out before OpenCode stores it: with <see cref="OnSessionPrompt"/>
    /// from a prompt, and with <see cref="OnToolExecuteAfter"/> from a tool's result.
    /// </para>
    /// <para>An exception stops the request, and the run fails. The whole conversation goes to the application and back in every step.</para>
    /// </remarks>
    public Func<SessionContextHook, CancellationToken, ValueTask>? OnSessionContext { get; set; }

    /// <summary>Gets or sets the hook after a request to a model failed. It decides whether OpenCode tries again, and after which time.</summary>
    /// <remarks>
    /// OpenCode asks it also for an error after which it would give up, for example a token that has expired, and before each of up to ten
    /// more attempts. It refuses nothing: after an exception, which the agent logs, or without the application, OpenCode decides by itself.
    /// </remarks>
    public Func<SessionRetryHook, CancellationToken, ValueTask>? OnSessionRetry { get; set; }

    /// <summary>Gets or sets the hook before a session stops, because the agent has nothing more to do. A message that the hook adds to the session keeps the agent working, and the run goes on.</summary>
    /// <remarks>
    /// <para>
    /// Add it with the SDK: <c>client.Sessions.GetSessionClient(idle.SessionId).AddSyntheticMessageAsync(…)</c>. OpenCode asks again after
    /// each such message and has no limit, so give the hook one: otherwise the agent can work, and cost money, for ever.
    /// </para>
    /// <para>
    /// It is not asked after a failure or an interruption. After an exception, which the agent logs, or without the application, the session
    /// stops as usual. OpenCode marks this hook as experimental and can change it in every version. So this member is marked, too.
    /// </para>
    /// </remarks>
    [Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
    public Func<SessionIdleHook, CancellationToken, ValueTask>? OnSessionIdle { get; set; }

    /// <summary>Gets or sets the hook before each step of the agent. It can give the model a message, for example a fact that has changed since the last step.</summary>
    /// <remarks>
    /// The messages stay in the session, and every later request has them too. So add one only when there is something new. After an exception,
    /// which the agent logs, or without the application, the step goes on without a message. It is experimental, as <see cref="OnSessionIdle"/> is.
    /// </remarks>
    [Experimental("OPENCODE001", UrlFormat = "https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/master/docs/guide/experimental.md#opencode001")]
    public Func<SessionStepHook, CancellationToken, ValueTask>? OnSessionStep { get; set; }
}
