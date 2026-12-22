using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests;

#pragma warning disable OPENCODE001 // The SDK marks its client-hosted tools and its read of a session's prompt as experimental.
public sealed class OpenCodeAgentToolTests : IDisposable
{
    private const string Prefix = "app_" + FakeOpenCode.SessionId;
    private readonly FakeOpenCode _fake = new();
    private readonly List<string> _trace = [];
    private readonly RecordingLogger _logger = new();
    private ClientMcpOptions? _connected;

    public void Dispose() => _logger.Dispose();

    [Test]
    public async Task RunAsync_Should_Send_The_Prompt_Only_When_OpenCode_Offers_The_Functions()
    {
        // The previous run's connection, nothing, then this run's.
        Offered([Prefix + "_get_weather"], [], ["read"], ["read", Prefix + "_get_weather"]);
        _fake.OnPrompt(prompt =>
        {
            _trace.Add("prompt");
            return [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()];
        });
        await using var agent = Agent(Weather());

        await agent.RunAsync("hello");

        await Assert.That(_trace).IsEquivalentTo(["offered", "offered", "connect", "offered", "offered", "prompt", "close"], CollectionOrdering.Matching);
        await Assert.That(_connected?.Name).IsEqualTo(Prefix);
        await Assert.That(_connected?.Location?.Directory).IsEqualTo("test-directory");
        var tool = _connected!.Tools.Single(); // The run connected.
        await Assert.That((tool.Name, tool.Description)).IsEqualTo(("get_weather", "The weather of a city."));
        await Assert.That(tool.InputSchema?.GetProperty("properties").TryGetProperty("city", out _)).IsTrue();
    }

    [Test]
    public async Task RunAsync_Should_Show_The_Functions_Own_Name()
    {
        Offered([], [Prefix + "_get_weather"]);
        var input = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.ToolStarted("c1", Prefix + "_get_weather"), TurnEvents.ToolCalled("c1", input),
            TurnEvents.ToolSucceeded("c1", "sunny"), TurnEvents.ToolStarted("c2", Prefix + "_other"), TurnEvents.ToolCalled("c2", input), TurnEvents.ToolSucceeded("c2", ""), TurnEvents.Succeeded()]);
        await using var agent = Agent(Weather());

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Select(call => call.Name))
            .IsEquivalentTo(["get_weather", Prefix + "_other"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("text", "sunny in Oslo", false)]
    [Arguments("record", """{"city":"Oslo","degrees":4}""", false)]
    [Arguments("failure", "Error: Function failed.", true)]
    [Arguments("file", "Error: Function failed.", true)]
    public async Task Function_Should_Answer_The_Model(string kind, string expected, bool isError)
    {
        var function = kind switch
        {
            "text" => Weather(),
            "record" => AIFunctionFactory.Create((string city) => new { city, degrees = 4 }, "get_weather",
                serializerOptions: new JsonSerializerOptions(AIJsonUtilities.DefaultOptions) { WriteIndented = false }),
            "file" => AIFunctionFactory.Create(() => new DataContent("data:application/pdf;base64,aGk="), "get_weather"),
            _ => AIFunctionFactory.Create(string () => throw new InvalidOperationException("the database password is wrong"), "get_weather"),
        };

        var result = await CallAsync(function, FakeOpenCode.SessionId);

        await Assert.That(result.IsError ?? false).IsEqualTo(isError);
        await Assert.That(result.Content.Single().Text).IsEqualTo(expected);
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Error)).IsEqualTo(isError ? 1 : 0);
    }

    [Test]
    public async Task Function_Should_Return_Text_And_Images_In_Order()
    {
        var function = AIFunctionFactory.Create(IEnumerable<AIContent> () => [new TextContent("before"), new DataContent("data:image/png;base64,aGk=")], "get_weather");

        var result = await CallAsync(function, FakeOpenCode.SessionId);

        await Assert.That(result.Content.Select(part => $"{part.Type} {part.Text ?? part.Data} {part.MimeType}"))
            .IsEquivalentTo(["text before ", "image aGk= image/png"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("ses_child", true)]
    [Arguments("ses_foreign", false)]
    [Arguments(null, false)]
    public async Task Function_Should_Run_Only_For_The_Runs_Sessions(string? caller, bool expected)
    {
        _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        _fake.AddSession("ses_foreign", parentId: null);
        var calls = 0;

        var result = await CallAsync(AIFunctionFactory.Create(() => ++calls, "get_weather"), caller);

        await Assert.That(calls).IsEqualTo(expected ? 1 : 0);
        await Assert.That(result.IsError ?? false).IsEqualTo(!expected);
    }

    [Test]
    public async Task Function_Should_Be_Cancelled_When_The_Run_Ends()
    {
        Offered([], [Prefix + "_get_weather"]);
        Task<ClientMcpToolResult>? call = null;
        using var never = new SemaphoreSlim(0);
        await using var agent = Agent(AIFunctionFactory.Create((CancellationToken token) => never.WaitAsync(token), "get_weather"));
        await foreach (var _ in agent.RunStreamingAsync("hello"))
        {
            call ??= _connected!.Tools.Single().Handler(JsonSerializer.SerializeToElement(new { }), new ClientMcpToolContext(FakeOpenCode.SessionId)); // The run connected.
        }

        await Assert.That((await call!).IsError).IsTrue(); // The run had an update.
        await Assert.That(_logger.Entries).IsEmpty();
    }

    [Test]
    [Arguments(null, false, "execute=deny *_get_weather=ask", false)]
    [Arguments("*=allow", false, "*=allow execute=deny *_get_weather=ask", false)]
    [Arguments("execute=allow", false, "execute=allow *_get_weather=ask", false)]
    [Arguments("*_get_weather=allow", false, "*_get_weather=allow execute=deny", true)]
    [Arguments("*_get_?eather=deny", false, "*_get_?eather=deny execute=deny", false)]
    [Arguments("*_other=allow", true, "*_other=allow execute=deny", false)]
    [Arguments("execute=deny *_get_weather=ask", false, null, false)]
    public async Task RunAsync_Should_Complete_The_Sessions_Rules(string? existing, bool withoutApproval, string? expected, bool warns)
    {
        Offered([], [Prefix + "_get_weather"]);
        var rules = existing?.Split(' ').Select(rule => rule.Split('=')).Select(parts =>
            new PermissionRule { Action = parts[0], Resource = "*", Effect = new PermissionEffect(parts[1]) }).ToArray();
        _fake.Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new SessionResponse
        {
            Status = 200,
            Session = FakeOpenCode.SessionInfo(FakeOpenCode.SessionId, parentId: null) with { Permissions = rules },
        });
        IReadOnlyList<PermissionRule>? sent = null;
        _fake.Session.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => { sent = call.Arg<SessionUpdateRequest>().Permissions.Value; return new SessionUpdateResponse { Status = 204 }; });
        await using var agent = Agent(withoutApproval ? Weather() : new ApprovalRequiredAIFunction(Weather()));

        await agent.RunAsync("hello");

        await Assert.That(sent is null ? null : string.Join(' ', sent.Select(rule => $"{(rule.Action.StartsWith(Prefix, StringComparison.Ordinal) ? "*" + rule.Action[Prefix.Length..] : rule.Action)}={rule.Effect}"))).IsEqualTo(expected);
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Warning)).IsEqualTo(warns ? 1 : 0);
    }

    [Test]
    [Arguments("offered")]
    [Arguments("failed")]
    [Arguments("cancelled")]
    [Arguments("left behind")]
    public async Task RunAsync_Should_Delete_The_Helper_Session_Of_Code_Mode(string scenario)
    {
        var helper = _fake.AddSession("ses_helper", parentId: null);
        using var cancellation = new CancellationTokenSource();
        Offered(["execute"]);
        SessionCreateRequest? request = null;
        _fake.Sessions.CreateSessionAsync(Arg.Any<SessionCreateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            request = call.Arg<SessionCreateRequest>();
            return new SessionCreateResponse { Status = 200, Session = FakeOpenCode.SessionInfo("ses_helper", parentId: null) };
        });
        _fake.Experimental.GetSessionContextUsageAsync("ses_helper", Arg.Any<ExperimentalSessionContextUsageRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            if (scenario == "failed") { throw new OpenCodeTransportException("connection lost"); }
            if (scenario == "cancelled") { await cancellation.CancelOnWorkerAsync(); call.Arg<CancellationToken>().ThrowIfCancellationRequested(); }
            return FakeOpenCode.ContextUsage([Prefix + "_get_weather"]);
        });
        helper.RemoveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(scenario == "left behind"
            ? Task.FromException<SessionRemoveResponse>(new OpenCodeTransportException("connection lost")) : Task.FromResult(new SessionRemoveResponse { Status = 204 }));
        await using var agent = Agent(Weather());
        var session = await agent.CreateSessionAsync(FakeOpenCode.SessionId);

        Exception? error = null;
        try { await agent.RunAsync("hello", session, cancellationToken: cancellation.Token); }
        catch (Exception failure) { error = failure; }

        await Assert.That(error?.GetType()).IsEqualTo(scenario switch { "failed" => typeof(OpenCodeTransportException), "cancelled" => typeof(OperationCanceledException), _ => null });
        await helper.Received(1).RemoveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Is<CancellationToken>(token => token.CanBeCanceled));
        await Assert.That(request?.Permissions.Value?.Select(rule => (rule.Action, rule.Effect))).IsEquivalentTo(
            [("*", PermissionEffect.Deny), (Prefix + "_*", PermissionEffect.Allow)], CollectionOrdering.Matching);
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Warning)).IsEqualTo(scenario == "left behind" ? 1 : 0);
    }

    [Test]
    [Arguments(false, "is only a declaration")]
    [Arguments(true, "Two tools have the name 'get_weather'")]
    public async Task Constructor_Should_Refuse_Tools_That_OpenCode_Cannot_Call(bool twice, string expected)
    {
        IList<AIFunctionDeclaration> tools = twice
            ? [Weather(), AIFunctionFactory.Create(() => "", "get weather")]
            : [AIFunctionFactory.CreateDeclaration("get_weather", "", JsonSerializer.SerializeToElement(new { }))];

        await Assert.That(() => new OpenCodeAgent(_fake.Client, tools: tools)).Throws<ArgumentException>().WithMessageContaining(expected, StringComparison.Ordinal);
    }

    [Test]
    public async Task AsAIAgent_Should_Set_The_Instructions_In_Every_Run()
    {
        await using var agent = (OpenCodeAgent)_fake.Client.AsAIAgent(id: "id", name: "name", description: "description", tools: [], instructions: "Answer in French.");
        var session = await agent.CreateSessionAsync(FakeOpenCode.SessionId);

        await agent.RunAsync("hello", session);
        _fake.Emit(TurnEvents.Connected());
        await agent.RunAsync("hello again", session);

        await Assert.That((agent.Id, agent.Name, agent.Description)).IsEqualTo(("id", "name", "description"));
        await _fake.Experimental.Received(2).SetSessionInstructionsEntryAsync(FakeOpenCode.SessionId, "agent-framework",
            Arg.Is<ExperimentalSessionInstructionsEntryPutRequest>(request => request.Value.GetString() == "Answer in French."), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
        await Assert.That(_connected).IsNull();
    }

    [Test]
    public async Task AsAIAgent_Should_Use_The_Options()
    {
        await using var agent = (OpenCodeAgent)_fake.Client.AsAIAgent(new OpenCodeAgentOptions { Title = "from the options" }, id: "id", name: "name", description: "description");

        await agent.RunAsync("hello");

        await Assert.That((agent.Id, agent.Name, agent.Description)).IsEqualTo(("id", "name", "description"));
        await _fake.Sessions.Received(1).CreateSessionAsync(Arg.Is<SessionCreateRequest>(request => request.Title == "from the options"), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    private static AIFunction Weather() => AIFunctionFactory.Create((string city) => "sunny in " + city, "get_weather", "The weather of a city.");

    private OpenCodeAgent Agent(AIFunctionDeclaration tool) => new(_fake.Client, tools: [tool], loggerFactory: _logger)
    {
        ConnectTools = options =>
        {
            _trace.Add("connect");
            _connected = options;
            return new Connection(() => _trace.Add("close"));
        },
    };

    /// <summary>What each read of the session's prompt offers; the last one stays.</summary>
    private void Offered(params string[][] reads)
    {
        var read = 0;
        _fake.Experimental.GetSessionContextUsageAsync(FakeOpenCode.SessionId, Arg.Any<ExperimentalSessionContextUsageRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _trace.Add("offered");
            return FakeOpenCode.ContextUsage(reads[Math.Min(read++, reads.Length - 1)]);
        });
    }

    /// <summary>Calls the function in the middle of a run, as OpenCode does.</summary>
    private async Task<ClientMcpToolResult> CallAsync(AIFunction function, string? caller)
    {
        Offered([], [Prefix + "_get_weather"]);
        ClientMcpToolResult? result = null;
        await using var agent = Agent(function);
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("calling"), TurnEvents.Succeeded()]);
        await foreach (var update in agent.RunStreamingAsync("hello"))
        {
            if (update.Text == "calling")
            {
                result = await _connected!.Tools.Single().Handler(JsonSerializer.SerializeToElement(new { city = "Oslo" }), new ClientMcpToolContext(caller)); // The run connected.
            }
        }

        return result!; // The run emitted the text.
    }

    private sealed class Connection(Action close) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            close();
            return default;
        }
    }

    private sealed class RecordingLogger : ILoggerFactory, ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public void AddProvider(ILoggerProvider provider) { }
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }
}
#pragma warning restore OPENCODE001
