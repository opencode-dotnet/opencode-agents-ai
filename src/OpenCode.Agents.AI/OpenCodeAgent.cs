using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCode.Agents.AI.Answers;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Agents.AI.Forms;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Prompts;
using OpenCode.Agents.AI.Runs;
using OpenCode.Agents.AI.Telemetry;
using OpenCode.Agents.AI.Tools;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>
/// Represents an <see cref="AIAgent"/> that uses OpenCode to provide agentic capabilities.
/// </summary>
public sealed class OpenCodeAgent : AIAgent, IAsyncDisposable
{
    private const string DefaultName = "OpenCode Agent";
    private const string InstructionsKey = "agent-framework";
    private const string DefaultDescription = "An AI agent powered by OpenCode";

    /// <summary>The sessions in which a run is under way.</summary>
    private static readonly List<(OpenCodeClient Client, AgentSession Session)> Running = [];

    private readonly OpenCodeClient _client;
    private readonly string? _id;
    private readonly string _name;
    private readonly string _description;
    private readonly OpenCodeAgentOptions _options;
    private readonly bool _ownsClient;
    private readonly AgentTools _tools;
    private readonly ILogger _logger;
    /// <summary>The run options without an effect that the log has named already.</summary>
    private readonly ConcurrentDictionary<string, bool> _named = new(StringComparer.Ordinal);

    /// <summary>How long a queued message may wait for its turn to start; OpenCode's own client waits as long.</summary>
    internal TimeSpan InboxGrace { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long the run's work may show no sign of life after the connection was lost.</summary>
    internal TimeSpan LifeLimit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>How long a server that is gone or stuck may hold a run that has to stop.</summary>
    internal TimeSpan StopLimit { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>How long the functions of the session's previous run may still be there before this run connects its own.</summary>
    internal TimeSpan PreviousRunLimit { get; init; } = TimeSpan.FromSeconds(1);

#pragma warning disable OPENCODE001 // The SDK marks its client-hosted tools as experimental.
    /// <summary>Opens the connection that serves the application's functions; it needs a real client.</summary>
    internal Func<ClientMcpOptions, IAsyncDisposable> ConnectTools { get; init; }
#pragma warning restore OPENCODE001

    /// <summary>Initializes a new instance of the <see cref="OpenCodeAgent"/> class.</summary>
    /// <param name="client">The OpenCode client used to interact with the server.</param>
    /// <param name="options">The session configuration, tools, instructions and callbacks.</param>
    /// <param name="ownsClient">Whether the agent owns and disposes the client. Defaults to false.</param>
    /// <param name="id">The unique identifier for the agent.</param>
    /// <param name="name">The name of the agent.</param>
    /// <param name="description">The description of the agent.</param>
    /// <param name="loggerFactory">Optional logger factory used to create the agent's logger.</param>
    /// <exception cref="ArgumentException">Two tools have the same name.</exception>
    public OpenCodeAgent(OpenCodeClient client, OpenCodeAgentOptions options, bool ownsClient = false,
        string? id = null, string? name = null, string? description = null, ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        _client = client;
        _options = options;
        _tools = new AgentTools(options.Tools);
        _logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<OpenCodeAgent>();
        _tools.WarnAboutPlainNames(options.Permissions ?? [], _logger);
#pragma warning disable OPENCODE001 // The SDK marks its client-hosted tools as experimental.
        ConnectTools = client.Experimental.ConnectClientMcp;
#pragma warning restore OPENCODE001
        _ownsClient = ownsClient;
        _id = id;
        _name = name ?? DefaultName;
        _description = description ?? DefaultDescription;
    }

    /// <summary>Initializes a new instance of the <see cref="OpenCodeAgent"/> class.</summary>
    /// <param name="client">The OpenCode client used to interact with the server.</param>
    /// <param name="ownsClient">Whether the agent owns and disposes the client. Defaults to false.</param>
    /// <param name="id">The unique identifier for the agent.</param>
    /// <param name="name">The name of the agent.</param>
    /// <param name="description">The description of the agent.</param>
    /// <param name="tools">The application's own functions that the agent can call.</param>
    /// <param name="instructions">Optional instructions to add to the system prompt.</param>
    /// <param name="loggerFactory">Optional logger factory used to create the agent's logger.</param>
    /// <exception cref="ArgumentException">Two tools have the same name.</exception>
    public OpenCodeAgent(OpenCodeClient client, bool ownsClient = false, string? id = null, string? name = null,
        string? description = null, IList<AIFunction>? tools = null, string? instructions = null, ILoggerFactory? loggerFactory = null)
        : this(client, new OpenCodeAgentOptions { Tools = tools?.ToArray(), Instructions = instructions }, ownsClient, id, name, description, loggerFactory)
    {
    }

    /// <inheritdoc/>
    protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) =>
        new(new OpenCodeAgentSession());

    /// <summary>Creates an agent session that continues an existing OpenCode conversation.</summary>
    /// <param name="sessionId">The OpenCode session ID to continue.</param>
    /// <returns>A new agent session referring to that conversation.</returns>
    public ValueTask<AgentSession> CreateSessionAsync(string sessionId) =>
        new(new OpenCodeAgentSession { SessionId = sessionId });

    /// <inheritdoc/>
    protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (session is not OpenCodeAgentSession typedSession)
        {
            throw new InvalidOperationException($"The provided session type '{session.GetType().Name}' is not compatible with this agent. Only sessions of type '{nameof(OpenCodeAgentSession)}' can be serialized by this agent.");
        }

        return new(typedSession.Serialize(jsonSerializerOptions));
    }

    /// <inheritdoc/>
    protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) =>
        new(OpenCodeAgentSession.Deserialize(serializedState, jsonSerializerOptions));

    /// <inheritdoc/>
    protected override async Task<Microsoft.Agents.AI.AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var settings = ReadOptions(options, session);
        if (settings.Fetches is { } prompt) { return await FetchAsync(messages, session, prompt, cancellationToken).ConfigureAwait(false); }
        if (settings.InBackground && FindInApplication(settings).ToArray() is var reasons)
        {
            if (reasons.Length == 0)
            {
                RunPrompt? sent = null;
                await foreach (var update in RunAloneAsync(messages, session, settings, onlySends: true, cancellationToken).ConfigureAwait(false)) { sent = (RunPrompt?)update.RawRepresentation; }
                return BackgroundAnswer.SoFar(sent!, Id, []); // The setup asks for it.
            }

            if (_named.TryAdd(nameof(options.AllowBackgroundResponses), true)) { _logger.NotInBackground(string.Join(", ", reasons)); }
        }

        return await RunCoreStreamingAsync(messages, session, options, cancellationToken).ToAgentResponseAsync(cancellationToken).ConfigureAwait(false);
    }

    private RunSettings ReadOptions(AgentRunOptions? options, AgentSession? session)
    {
        var settings = RunSettings.From(options, (session as OpenCodeAgentSession)?.SessionId);
        var unused = settings.Unused.Where(name => _named.TryAdd(name, true)).ToArray();
        if (unused.Length != 0) { _logger.RunOptionsUnused(string.Join(", ", unused)); }
        return settings;
    }

    /// <summary>What OpenCode cannot reach while no run of the application is there.</summary>
    private IEnumerable<string> FindInApplication(RunSettings settings)
    {
        if (_tools.Functions.Count != 0) { yield return "functions"; }
        if (_options.Hooks is not null) { yield return "hooks"; }
        if (_options.Providers is { Count: > 0 }) { yield return "model endpoints"; }
        if (_options.Skills is { Count: > 0 }) { yield return "skills"; }
        if (_options.Agents is { Count: > 0 }) { yield return "agents"; }
        if (_options is { McpServersPerSession: true, McpServers.Count: > 0 }) { yield return "MCP servers for one session"; }
        if (!settings.IsEmpty) { yield return "functions, instructions or a form of the answer for one run"; }
    }

    private async Task<Microsoft.Agents.AI.AgentResponse> FetchAsync(IEnumerable<ChatMessage> messages, AgentSession? session, RunPrompt prompt, CancellationToken cancellationToken)
    {
        if (messages.Any()) { throw new InvalidOperationException("A run with a continuation token only fetches an answer, so it takes no messages. Send them in a run of their own."); }
        if (session is not null && (session as OpenCodeAgentSession)?.SessionId != prompt.SessionId) { throw new InvalidOperationException("The continuation token belongs to another session. Pass the one in which the work began."); }
        var tags = new RunTags(Activity.Current);
        tags.Session(prompt.SessionId);
        var ownership = new SessionOwnership(_client.Sessions, prompt.SessionId);
        var callback = new CallerCallback(StopLimit, _logger, leavesOpen: true);
        var permissions = new PermissionResponder(_client.Sessions, prompt.SessionId, ownership, _options.OnPermissionRequest, callback, nameToDecideBy: name => _tools.NameToDecideBy(prompt.SessionId, name, _logger));
        var forms = new FormResponder(_client, prompt.SessionId, ownership, new FormOrigin(_client, prompt.SessionId, ownership, _logger), _options.OnFormRequest, callback, _logger);
        var mapper = new TurnEventMapper(Id, prompt.Id, name => _tools.DisplayName(prompt.SessionId, name)) { AuthorName = Name };
        var jobs = new BackgroundJobs(_client, prompt, InboxGrace, LifeLimit, _logger, cancellationToken);
        await using var jobsLifetime = jobs.ConfigureAwait(false);
        return await new BackgroundAnswer(_client, prompt, new TurnRefresh(_client, prompt, permissions, forms, mapper), jobs, tags, _logger).ReadAsync(Id, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(
        IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var settings = ReadOptions(options, session);
        if (settings.Fetches is not null) { throw new NotSupportedException("An OpenCode agent fetches an answer with RunAsync. A stream does not go on from a continuation token."); }
        return RunAloneAsync(messages, session, settings, onlySends: false, cancellationToken);
    }

    /// <summary>Two runs in one session would share its functions, instructions and callbacks. So the second one is refused before it sends anything.</summary>
    private async IAsyncEnumerable<AgentResponseUpdate> RunAloneAsync(IEnumerable<ChatMessage> messages, AgentSession? session, RunSettings settings, bool onlySends,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        session ??= await CreateSessionAsync(cancellationToken).ConfigureAwait(false);
        var id = (session as OpenCodeAgentSession)?.SessionId;
        lock (Running)
        {
            // A new session gets its ID during the run.
            if (Running.Exists(run => run.Client == _client && (run.Session == session || (id is not null && (run.Session as OpenCodeAgentSession)?.SessionId == id)))) { throw new InvalidOperationException($"The OpenCode session '{id ?? "(new)"}' is in use by another run of this client. Wait until that run has ended, or use another session. A stream ends when it is read to its end or disposed of."); }
            Running.Add((_client, session));
        }

        try
        {
            var updates = onlySends || settings.IsEmpty ? RunTurnAsync(messages, session, new TurnSetup(_tools, settings) { OnlySends = onlySends }, cancellationToken) : RunWithSettingsAsync(messages, session, settings, cancellationToken);
            await foreach (var update in updates.WithCancellation(cancellationToken).ConfigureAwait(false)) { yield return update; }
        }
        finally
        {
            lock (Running) { Running.Remove((_client, session)); }
        }
    }

    /// <summary>
    /// A run that has more than the agent. OpenCode's API takes no form for an answer, so the model gives it by calling a function, and is asked
    /// once more when its turn ends without it.
    /// </summary>
    private async IAsyncEnumerable<AgentResponseUpdate> RunWithSettingsAsync(IEnumerable<ChatMessage> messages, AgentSession session, RunSettings settings,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var tools = _tools.With(settings.Functions);
        var answer = settings.Format is { } format ? new StructuredAnswer(format, tools) : null;
        if (answer is not null) { tools = tools.With(answer); }
        var calls = new RunCalls(tools);
        AgentResponseUpdate? last = null;
        try
        {
            foreach (var again in new[] { false, true })
            {
                if (again && (answer is not { Json: null } || tools.CallsForCaller.Any())) { break; }
                await foreach (var update in RunTurnAsync(again ? [] : messages, session, new TurnSetup(tools, settings, again), cancellationToken).ConfigureAwait(false))
                {
                    last = calls.WithoutOwnCalls(update);
                    yield return answer?.WithoutText(last) ?? last;
                }
            }
        }
        finally
        {
            // After a crash the rules stay, and the next run of this kind takes them back.
            if (session is OpenCodeAgentSession { SessionId: { } sessionId }) { await WithdrawAsync(sessionId, tools, settings).ConfigureAwait(false); }
        }

        var taken = calls.Take();
        if (answer is not null && (answer.Json is not null || taken.Count == 0)) { yield return Closing("answer", [new TextContent(answer.Json ?? throw answer.Missing())]); }
        if (taken.Count == 0) { yield break; }
        var closing = Closing("calls", [.. taken]);
        yield return answer?.WithoutText(closing) ?? closing;

        AgentResponseUpdate Closing(string kind, IList<AIContent> contents) =>
            new(ChatRole.Assistant, contents) { AgentId = Id, AuthorName = Name, ResponseId = last?.ResponseId, MessageId = $"{last?.ResponseId}-{kind}", CreatedAt = last?.CreatedAt };
    }

    private async IAsyncEnumerable<AgentResponseUpdate> RunTurnAsync(
        IEnumerable<ChatMessage> messages, AgentSession session, TurnSetup setup,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var activity = Activity.Current;
        var functions = setup.Tools;
        var input = messages.ToArray();
        var texts = PromptText.Of(input, Name);
        var files = PromptFiles.From(input);
        if (session is not OpenCodeAgentSession typedSession)
        {
            throw new InvalidOperationException($"The provided session type '{session.GetType().Name}' is not compatible with this agent. Only sessions of type '{nameof(OpenCodeAgentSession)}' can be used by this agent.");
        }

        await ServerVersion.CheckAsync(_client, _logger, cancellationToken).ConfigureAwait(false);
        var continues = typedSession.SessionId is not null;
        var sessionId = typedSession.SessionId ??= await CreateServerSessionAsync(cancellationToken).ConfigureAwait(false);
        var tags = new RunTags(activity);
        tags.Session(sessionId);
        // First, because the agent profiles, the MCP servers and the functions belong to a directory. This can wait for other work in the
        // session, whose events are not this run's.
        if (continues) { await SessionDirectory.ApplyAsync(_client, sessionId, _options.Directory, cancellationToken).ConfigureAwait(false); }
        var pump = EventPump.Start(_client.Events, cancellationToken);
        await using var pumpLifetime = pump.ConfigureAwait(false);
        if (!await pump.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)
            || !pump.Reader.TryRead(out var first) || first.Type != "server.connected")
        {
            throw new InvalidOperationException("The event stream did not start with a server.connected frame.");
        }

        await SwitchAsync(_client.Sessions.GetSessionClient(sessionId), cancellationToken).ConfigureAwait(false);
        if (setup.Settings.InstructionsAfter(_options.Instructions, sessionId) is { Length: > 0 } instructions) { await SetInstructionsAsync(sessionId, instructions, cancellationToken).ConfigureAwait(false); }
        await McpServerSetup.AddAsync(_client, sessionId, _options.McpServersPerSession ? null : _options.McpServers, _logger, cancellationToken).ConfigureAwait(false);
        var additions = await BridgeAdditions.FromAsync(_options, cancellationToken).ConfigureAwait(false);
        var applied = await SessionRules.PlanAsync(_client, sessionId, [.. additions.AllowForSession()], _options.Permissions, functions, _logger, cancellationToken).ConfigureAwait(false);
        var tools = await OrRulesAsBeforeAsync(applied, () => OpenToolsAsync(sessionId, applied, functions, cancellationToken)).ConfigureAwait(false);
        await using var toolsLifetime = tools.ConfigureAwait(false);
        var answerRequest = functions.Answer?.Request(sessionId, AgentTools.UsesCodeMode(applied?.Session.Permissions ?? []), setup.Again);
        var promptId = $"msg_{Guid.NewGuid():N}";
        var hooks = await OrRulesAsBeforeAsync(applied, () => HookConnection.OpenAsync(new BridgeSetup(_client, _options.InstallBridge, BridgeSetup.LoadLimit), sessionId, new HookCallbacks(_options.Hooks ?? new OpenCodeHooks(), _options.Providers ?? new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal), name => functions.NameToDecideBy(sessionId, name, _logger), name => functions.ModelName(sessionId, name), name => functions.IsRunFunction(sessionId, name), (name, failed) => functions.NameToDecideBy(sessionId, name, _logger, failed ? "failed, and its error is withheld" : "has run, but its result is withheld"), answerRequest is null ? null : (promptId, answerRequest)), additions, pump.Fail, _logger, cancellationToken)).ConfigureAwait(false);
        await using var hooksLifetime = hooks.ConfigureAwait(false);
        if (applied is { Additions.Count: > 0 }) { hooks.BeforeRelease = () => WithdrawAdditionsAsync(applied); }
        var prompt = await SendAsync(sessionId, applied, hooks, new SessionPromptRequest
        {
            Id = promptId,
            Text = string.Join('\n', answerRequest is null ? texts : texts.Append(answerRequest)),
            Files = files,
            Skills = hooks.Proof,
            Delivery = SessionInboxDelivery.Queue,
        }, cancellationToken).ConfigureAwait(false);
        if (setup.OnlySends)
        {
            yield return new AgentResponseUpdate { RawRepresentation = prompt };
            yield break;
        }

        var ownership = new SessionOwnership(_client.Sessions, sessionId);
        var callback = new CallerCallback(StopLimit, _logger);
        var permissions = new PermissionResponder(_client.Sessions, sessionId, ownership, _options.OnPermissionRequest, callback, name => functions.IsRunFunction(sessionId, name), name => functions.NameToDecideBy(sessionId, name, _logger));
        var forms = new FormResponder(_client, sessionId, ownership, new FormOrigin(_client, sessionId, ownership, _logger), _options.OnFormRequest, callback, _logger);
        var mapper = new TurnEventMapper(Id, promptId, name => functions.DisplayName(sessionId, name)) { AuthorName = Name };
        var jobs = new BackgroundJobs(_client, prompt, InboxGrace, LifeLimit, _logger, cancellationToken);
        var reader = new TurnReader(prompt, mapper, permissions, forms, new TurnRefresh(_client, prompt, permissions, forms, mapper), jobs, ownership, hooks, tags) { HasCallsForCaller = () => functions.CallsForCaller.Any() };
        try
        {
            await using var jobsLifetime = jobs.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await permissions.ReconcileAsync(cancellationToken).ConfigureAwait(false);
            await forms.ReconcileAsync(cancellationToken).ConfigureAwait(false);
            // The bridge has started them before OpenCode took the prompt.
            await McpServerSetup.CheckAsync(_client, sessionId, additions.McpServers.Keys, _logger, cancellationToken).ConfigureAwait(false);
            await foreach (var update in reader.ReadAsync(pump.Reader, cancellationToken).ConfigureAwait(false))
            {
                yield return update;
            }
        }
        finally
        {
            // The caller cancelled or stopped reading, or the run failed on this side: nothing of it may go on unattended. After a failed
            // turn its background jobs go on, as in OpenCode, but not when they have hooks: nobody would answer them.
            if (!reader.Finished || (reader.Failed && hooks.IsOpen)) { await StopAsync(prompt, reader.Delivered, jobs.Subagents, hooks).ConfigureAwait(false); }
        }
    }

    /// <summary>Takes back from the session what was only for this run.</summary>
    private async Task WithdrawAsync(string sessionId, AgentTools tools, RunSettings settings)
    {
        using var limit = new CancellationTokenSource(StopLimit);
        try
        {
            if (tools.RunRules.Count != 0) { await SessionRules.WithdrawAsync(_client.Sessions.GetSessionClient(sessionId), tools.RunRules, limit.Token).ConfigureAwait(false); }
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException)
        {
            _logger.RunRuleLeft(error, sessionId, string.Join(", ", tools.RunRules.Select(rule => rule.Action)));
        }

        try
        {
            if (settings.Instructions is not null) { await SetInstructionsAsync(sessionId, _options.Instructions, limit.Token).ConfigureAwait(false); }
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException)
        {
            _logger.InstructionsLeft(error, sessionId);
        }
    }

    private async Task<ToolConnection> OpenToolsAsync(string sessionId, AppliedRules? applied, AgentTools functions, CancellationToken cancellationToken)
    {
        await SessionRules.WriteAsync(_client, applied, cancellationToken).ConfigureAwait(false);
        return await ToolConnection.OpenAsync(_client, functions, sessionId, applied?.Session, ConnectTools, PreviousRunLimit, _logger, cancellationToken).ConfigureAwait(false);
    }

    private async Task WithdrawAdditionsAsync(AppliedRules applied)
    {
        using var limit = new CancellationTokenSource(StopLimit);
        try
        {
            await SessionRules.WithdrawAdditionsAsync(_client.Sessions.GetSessionClient(applied.Session.Id), applied, limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException or ObjectDisposedException)
        {
            _logger.RunRuleLeft(error, applied.Session.Id, string.Join(", ", applied.Additions.Select(rule => $"{rule.Action} {rule.Resource}")));
        }
    }

    /// <summary>A step before the prompt. When it fails, the run leaves no rule.</summary>
    private async Task<T> OrRulesAsBeforeAsync<T>(AppliedRules? applied, Func<Task<T>> step)
    {
        try
        {
            return await step().ConfigureAwait(false);
        }
        catch
        {
            await RestoreRulesAsync(applied).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Only for a run whose prompt OpenCode certainly does not have: otherwise the turn could go on without the application's rules. A rule for a
    /// skill or an agent that stays would open somebody else's, whose ID was the reason for the refusal.
    /// </summary>
    private async Task RestoreRulesAsync(AppliedRules? applied)
    {
        if (applied is null || applied.Before.SequenceEqual(applied.Session.Permissions ?? [])) { return; }
        using var limit = new CancellationTokenSource(StopLimit);
        try
        {
            await _client.Sessions.GetSessionClient(applied.Session.Id).UpdateAsync(new SessionUpdateRequest { Permissions = applied.Before.ToList() }, cancellationToken: limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException)
        {
            _logger.RulesLeft(error, applied.Session.Id);
        }
    }

    private async Task StopAsync(RunPrompt prompt, bool delivered, IReadOnlyCollection<string> subagents, HookConnection hooks)
    {
        await hooks.CancelCallbacksAsync().ConfigureAwait(false);
        using var limit = new CancellationTokenSource(StopLimit);
        var stop = new RunCancellation(_client, prompt, _logger, limit.Token);
        await stop.CancelAsync(delivered, subagents, hooks.IsOpen).ConfigureAwait(false);
        if (stop.Failed) { hooks.RefuseFromNowOn(); }
    }

    private async Task<RunPrompt> SendAsync(string sessionId, AppliedRules? applied, HookConnection hooks, SessionPromptRequest request, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested) { await RestoreRulesAsync(applied).ConfigureAwait(false); }
        cancellationToken.ThrowIfCancellationRequested();
        using var limit = new CancellationTokenSource();
        try
        {
            var sending = _client.Sessions.GetSessionClient(sessionId).PromptAsync(request, cancellationToken: limit.Token);
            try
            {
                await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // A request that stops halfway leaves open whether the server took the prompt, so it gets time for its answer.
                limit.CancelAfter(StopLimit);
            }

            var admission = await sending.ConfigureAwait(false);
            return new RunPrompt(sessionId, request.Id.Value!, admission.Prompt.Time.Created); // The caller of this method sets the id.
        }
        catch (OpenCodeApiException error) when (error.Status < 500)
        {
            await RestoreRulesAsync(applied).ConfigureAwait(false);
            if (error.Error is not InvalidRequestError { Field: "skills" }) { throw; }
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException(await hooks.ExplainRefusalAsync(error.Message, cancellationToken).ConfigureAwait(false), error);
        }
        catch (Exception error) when (error is OpenCodeTransportException or OperationCanceledException or OpenCodeApiException { Status: >= 500 })
        {
            // The server can have taken the prompt although its answer was lost, also behind a gateway. Its stored message then has the time.
            // So the application's rules stay, too.
            await StopAsync(new RunPrompt(sessionId, request.Id.Value!, double.MaxValue), delivered: false, [], hooks).ConfigureAwait(false); // As above.
            cancellationToken.ThrowIfCancellationRequested();
            throw;
        }
    }

    /// <inheritdoc/>
    protected override string? IdCore => _id;

    /// <inheritdoc/>
    public override string Name => _name;

    /// <inheritdoc/>
    public override string Description => _description;

    /// <inheritdoc/>
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType == typeof(AIAgentMetadata)
            ? new AIAgentMetadata("opencode")
            : base.GetService(serviceType, serviceKey);
    }

    /// <summary>Releases the client when this agent owns it.</summary>
    /// <returns>A value task representing the completed disposal.</returns>
    public ValueTask DisposeAsync()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }

        return default;
    }

    private async Task<string> CreateServerSessionAsync(CancellationToken cancellationToken)
    {
        var created = await _client.Sessions.CreateSessionAsync(CreateSessionRequest(), cancellationToken: cancellationToken).ConfigureAwait(false);
        return created.Session.Id;
    }

    /// <summary>
    /// Selects the agent profile and the model in every run, in the order of OpenCode's own client. A new session has them already,
    /// and OpenCode ignores a switch to the current one.
    /// </summary>
    private async Task SwitchAsync(SessionClient session, CancellationToken cancellationToken)
    {
        if (_options.Agent is { } agent)
        {
            await session.SwitchAgentAsync(new SessionSwitchAgentRequest { Agent = agent }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        if (_options.Model is { } model)
        {
            await session.SwitchModelAsync(new SessionSwitchModelRequest { Model = model }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Sets them in every run, because another agent can have used the session in between.</summary>
    private async Task SetInstructionsAsync(string sessionId, string? instructions, CancellationToken cancellationToken)
    {
#pragma warning disable OPENCODE001 // The SDK marks a session's instruction entries as experimental.
        if (instructions is not { Length: > 0 })
        {
            await _client.Experimental.RemoveSessionInstructionsEntryAsync(sessionId, InstructionsKey, cancellationToken: cancellationToken).ConfigureAwait(false);
            return;
        }

        var value = JsonSerializer.SerializeToElement(instructions, OpenCodeAgentJsonUtilities.StringType);
        await _client.Experimental.SetSessionInstructionsEntryAsync(sessionId, InstructionsKey,
            new ExperimentalSessionInstructionsEntryPutRequest { Value = value }, cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore OPENCODE001
    }

    private SessionCreateRequest CreateSessionRequest()
    {
        var request = new SessionCreateRequest();
        if (_options.Model is { } model)
        {
            request = request with { Model = model };
        }

        if (_options.Agent is { } agent)
        {
            request = request with { Agent = agent };
        }

        if (_options.Directory is { } directory)
        {
            request = request with { Location = new LocationPublicRef { Directory = directory } };
        }

        if (_options.Title is { } title)
        {
            request = request with { Title = title };
        }

        if (_options.Permissions is { } permissions)
        {
            request = request with { Permissions = permissions.ToList() };
        }

        return request;
    }
}
