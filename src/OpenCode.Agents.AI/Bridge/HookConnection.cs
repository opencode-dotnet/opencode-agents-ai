using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>Answers the hooks of one run. It stays open until the run has stopped its work, so that no tool slips past a hook.</summary>
internal sealed class HookConnection : IAsyncDisposable
{
    public const string FailedText = "The application's check of this call failed, so the call was refused.";
    public const string WithheldText = "The tool ran, but its result is withheld because the application did not answer.";
    public const string WithheldErrorText = "The tool failed, and its error is withheld because the application did not answer.";
    private const string EndedText = "The run of the application has ended, so this was refused.";
    private const string NotSentText = "The application's hook for this model request failed, so the request was not sent.";
    private const string NotTakenText = "The application's hook for this prompt failed, so the prompt was not taken.";
    public const string ElsewhereText =
        "OpenCode works on this session where this package's bridge is not loaded, for example in a workspace, so the hooks would not be asked. It did not take the prompt.";
    public const string MovedText =
        "The session was moved to a directory where this package's bridge is not loaded, so the hooks of this run are not asked there. The run was stopped.";
    public const string LostText = "The connection to the bridge in the OpenCode server is lost, so the hooks of this run are not asked any more.";

    private readonly BridgeSetup _bridge;
    private readonly LocationSelector _location;
    private readonly HookCallbacks _hooks;
    private readonly BridgeAdditions _additions;
    private readonly Action<Exception> _fail;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _callbacks;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _pumpEnded = new(0);

    /// <summary>The hooks that arrived and whose answer the bridge may not have yet. It does not offer them again.</summary>
    private readonly Dictionary<string, Task> _answering = [with(StringComparer.Ordinal)];
    private readonly ConcurrentQueue<string> _answered = new();
    private string _registration = "";
    private bool _refuse;

    private HookConnection(BridgeSetup bridge, LocationSelector location, HookCallbacks hooks, BridgeAdditions additions, Action<Exception> fail, ILogger logger, CancellationToken run)
    {
        (_bridge, _location, _hooks, _additions, _fail, _logger) = (bridge, location, hooks, additions, fail, logger);
        _callbacks = CancellationTokenSource.CreateLinkedTokenSource(run);
    }

    /// <param name="bridge">Finds or installs the bridge.</param>
    /// <param name="sessionId">The run's session. Its subagents belong to it.</param>
    /// <param name="hooks">The application's hooks.</param>
    /// <param name="additions">What the application adds for its session. Without this and without a hook, nothing is registered.</param>
    /// <param name="fail">Ends the run: its hooks are not asked any more.</param>
    /// <param name="logger">Gets what the model must not see.</param>
    /// <param name="cancellationToken">The run's token.</param>
    public static async Task<HookConnection> OpenAsync(BridgeSetup bridge, string sessionId, HookCallbacks hooks, BridgeAdditions additions,
        Action<Exception> fail, ILogger logger, CancellationToken cancellationToken)
    {
        var location = new LocationSelector();
        var needed = hooks.Names.Count != 0 || !additions.IsEmpty;
        if (needed)
        {
            var info = await bridge.Client.Sessions.GetSessionClient(sessionId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
            location = new LocationSelector { Directory = info.Session.Location.Directory };
            await bridge.EnsureAsync(location.Directory, cancellationToken).ConfigureAwait(false);
        }

        var connection = new HookConnection(bridge, location, hooks, additions, fail, logger, cancellationToken);
        try
        {
            if (needed) { await connection.RegisterAsync(sessionId, cancellationToken).ConfigureAwait(false); }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Whether the run has hooks, or something that the bridge adds for it.</summary>
    public bool IsOpen => _registration.Length != 0;

    /// <summary>
    /// A skill that does not exist and that nobody can guess, for the run's prompt. The bridge takes it out at the place where OpenCode works on the session. That place can
    /// be a workspace, which OpenCode's API does not tell. Without the bridge there, OpenCode refuses the prompt before anything runs.
    /// </summary>
    public IReadOnlyList<PromptInputSkillAttachment>? Proof => !IsOpen ? null : [new PromptInputSkillAttachment { Id = $"{BridgeProtocol.PluginId}-{_registration}" }];

    /// <summary>
    /// OpenCode's hooks belong to a directory. The model, another session, another client or a person can move the session, or its parent, to a
    /// directory without the bridge. The run must not go on there as if its hooks were asked.
    /// </summary>
    /// <exception cref="InvalidOperationException">The bridge does not answer there.</exception>
    public async ValueTask CheckArrivalAsync(string directory, CancellationToken cancellationToken)
    {
        if (IsOpen && !await _bridge.AnswersAsync(directory, cancellationToken).ConfigureAwait(false)) { throw new InvalidOperationException(MovedText); }
    }

    /// <summary>Why OpenCode refused the prompt because of a skill: of <see cref="Proof"/>, of one that stands for the bridge's own refusal, or of one that a hook named.</summary>
    public async Task<string> ExplainRefusalAsync(string message, CancellationToken cancellationToken)
    {
        if (!message.Contains(BridgeProtocol.PluginId, StringComparison.Ordinal)) { return message; }
        var refusal = message.IndexOf(BridgeProtocol.PluginId + ": ", StringComparison.Ordinal);
        if (refusal >= 0)
        {
            // The bridge adds a random part, so that no skill can have the name.
            var reason = message[(refusal + BridgeProtocol.PluginId.Length + 2)..];
            return reason[..reason.LastIndexOf(" (", StringComparison.Ordinal)];
        }

        try
        {
            var bridge = await _bridge.Client.Rpc.CallAsync(BridgeProtocol.Hello, new BridgeAsk(_registration), _location, cancellationToken: cancellationToken).ConfigureAwait(false);
            return bridge?.Problems is [var problem, ..] ? problem.Describe() : ElsewhereText;
        }
        catch (OpenCodeException)
        {
            // The caller gets the refusal, not this. Where the bridge does not answer, the general reason is the right one.
            return ElsewhereText;
        }
    }

    /// <summary>
    /// What has to go while the bridge still has the names of what it added, and refuses them to everybody else: the rules that allow these names.
    /// Afterwards they would hold for somebody else's server, skill or agent of the same name.
    /// </summary>
    public Func<Task> BeforeRelease { get; set; } = () => Task.CompletedTask;

    /// <summary>The run could not stop its work on the server. Its tools are refused after the run, too.</summary>
    public void RefuseFromNowOn() => _refuse = true;

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!IsOpen) { return; }
            await CancelCallbacksAsync().ConfigureAwait(false);
            // Before the open call ends: without one, the bridge releases everything by itself after ten seconds.
            await BeforeRelease().ConfigureAwait(false);
            await _lifetime.CancelOnWorkerAsync().ConfigureAwait(false);
            await _pumpEnded.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            await Task.WhenAll(_answering.Values).ConfigureAwait(false);
            // The bridge refuses what is still open.
            await UnregisterAsync().ConfigureAwait(false);
        }
        finally
        {
            _pumpEnded.Dispose();
            _callbacks.Dispose();
            _lifetime.Dispose();
        }
    }

    /// <summary>The run stops: a hook that still waits is refused, so that OpenCode does not wait for it.</summary>
    public async Task CancelCallbacksAsync()
    {
        try
        {
            // The caller can stop reading without a cancellation, and then a callback would wait for a person for nothing.
            await _callbacks.CancelOnWorkerAsync().ConfigureAwait(false);
        }
        catch (AggregateException error)
        {
            // Thrown by what a callback registered for its cancellation. The caller gets the result of the run, not this.
            _logger.FunctionCancellationFailed(error);
        }
    }

    private async Task RegisterAsync(string sessionId, CancellationToken cancellationToken)
    {
        _registration = Guid.NewGuid().ToString("N");
        try
        {
            var registered = await _bridge.Client.Rpc.CallAsync(BridgeProtocol.Register, new BridgeRegister(_registration, sessionId, _hooks.Names, _additions.IsEmpty ? null : _additions), _location,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (registered?.Problem is { } problem) { throw new InvalidOperationException(problem.Describe()); }
        }
        catch
        {
            // Only the answer can be lost. The bridge would then refuse the session's tools after ten seconds.
            await UnregisterAsync().ConfigureAwait(false);
            _registration = "";
            throw;
        }

        _ = Task.Run(PumpAsync, CancellationToken.None);
    }

    /// <summary>Keeps one call open, in which the bridge delivers the next hook. The open call also tells the bridge that the application is there.</summary>
    private async Task PumpAsync()
    {
        try
        {
            while (true)
            {
                var clock = Stopwatch.StartNew();
                while (_answered.TryDequeue(out var id)) { _answering.Remove(id); }
                var delivery = await CallAsync(BridgeProtocol.Next, new BridgeNext(_registration, [.. _answering.Keys]), _lifetime.Token).ConfigureAwait(false);
                if (delivery is null || delivery.Lost) { throw new InvalidOperationException(LostText); }
                // OpenCode runs tools in parallel, so one callback that waits for a person must not hold up the others.
                if (delivery.Hook is { } hook) { _answering.Add(hook.Id, Task.Run(() => AnswerAsync(hook), CancellationToken.None)); }
                // The bridge waits before it says that nothing is there. One that does not must not load the server.
                else if (clock.Elapsed < BridgeSetup.Pause) { await Task.Delay(BridgeSetup.Pause, _lifetime.Token).ConfigureAwait(false); }
            }
        }
        catch (Exception error)
        {
            // A run that has ended needs no hooks any more.
            if (!_lifetime.IsCancellationRequested) { _fail(error); }
        }
        finally
        {
            _pumpEnded.Release();
        }
    }

    /// <summary>Asks the application once and sends its answer. It never throws.</summary>
    private async Task AnswerAsync(BridgeHook hook)
    {
        var answer = await DecideAsync(hook).ConfigureAwait(false);
        try
        {
            await CallAsync(BridgeProtocol.Answer, new BridgeAnswer(_registration, hook.Id, answer), _lifetime.Token).ConfigureAwait(false);
            _answered.Enqueue(hook.Id);
        }
        catch (Exception error)
        {
            // The call waits in the bridge for an answer that does not come. The end of the run refuses it.
            if (!_lifetime.IsCancellationRequested) { _fail(error); }
        }
    }

    /// <summary>No answer means no: a callback that fails or is cancelled refuses the call. Only a hook that refuses nothing leaves OpenCode its own way.</summary>
    private async Task<HookAnswer> DecideAsync(BridgeHook hook)
    {
        try
        {
            return await _hooks.AskAsync(hook, _callbacks.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (hook.Name is BridgeProtocol.SessionRetry or BridgeProtocol.SessionIdle or BridgeProtocol.SessionStep && !_callbacks.IsCancellationRequested)
        {
            _logger.HookIgnored(error, hook.Name);
            return new HookAnswer();
        }
        catch (OpenCodeToolException refusal)
        {
            return new HookAnswer { Refuse = refusal.Message };
        }
        catch (OperationCanceledException) when (_callbacks.IsCancellationRequested)
        {
            return new HookAnswer { Refuse = hook.Name == BridgeProtocol.ToolExecuteAfter ? AfterText(hook) : EndedText };
        }
        catch (Exception error)
        {
            _logger.HookFailed(error, hook.Name);
            return new HookAnswer { Refuse = hook.Name switch { BridgeProtocol.ToolExecuteAfter => AfterText(hook), BridgeProtocol.SessionModelRequest or BridgeProtocol.SessionContext => NotSentText, BridgeProtocol.SessionPrompt => NotTakenText, _ => FailedText } };
        }
    }

    /// <summary>OpenCode asks about a call that failed or was refused, too. The model must not read that such a tool ran.</summary>
    private static string AfterText(BridgeHook hook) => hook.Content.TryGetProperty("result", out _) ? WithheldText : WithheldErrorText;

    /// <summary>
    /// Repeats a call whose answer got lost, or that came while OpenCode loaded the bridge again. The bridge offers an open hook again and
    /// ignores a second answer, so repeating changes nothing.
    /// </summary>
    private async Task<TOutput?> CallAsync<TInput, TOutput>(RpcMethod<TInput, TOutput> method, TInput input, CancellationToken token)
    {
        for (var clock = Stopwatch.StartNew(); ;)
        {
            try
            {
                return await _bridge.Client.Rpc.CallAsync(method, input, _location, cancellationToken: token).ConfigureAwait(false);
            }
            catch (OpenCodeException error) when (error is OpenCodeTransportException || (error is OpenCodeRpcException { ErrorType: BridgeProtocol.Unavailable } && clock.Elapsed < _bridge.Limit))
            {
                await Task.Delay(BridgeSetup.Pause, token).ConfigureAwait(false);
            }
        }
    }

    private async Task UnregisterAsync()
    {
        using var limit = new CancellationTokenSource(_bridge.Limit);
        try
        {
            await CallAsync(BridgeProtocol.Unregister, new BridgeUnregister(_registration, _refuse), limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
        {
            // The bridge then refuses the session's calls outside a run with hooks. The caller gets the result of the run, not this.
            _logger.HooksNotReleased(error);
        }
    }
}
