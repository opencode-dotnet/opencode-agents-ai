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
    private const string Prefix = "app_5d07d60851";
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
    [Arguments(null, false)]
    [Arguments("*=allow", false)]
    [Arguments("*_get_weather=ask", false)]
    [Arguments("*_get_weather=ask?", true)]
    [Arguments("*_get_weather=allow", true)]
    public async Task Function_Should_Not_Run_Without_Approval_In_A_Subagent_From_An_Earlier_Run(string? rule, bool expected)
    {
        var child = _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        child.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new SessionResponse
        {
            Status = 200,
            Session = FakeOpenCode.SessionInfo("ses_child", FakeOpenCode.SessionId) with
            {
                Permissions = Rules(rule),
            },
        });

        var result = await CallAsync(new ApprovalRequiredAIFunction(Weather()), "ses_child");

        await Assert.That(result.IsError ?? false).IsEqualTo(!expected);
    }

    [Test]
    public async Task RunAsync_Should_Close_The_Connection_When_A_Function_Fails_On_Its_Cancellation()
    {
        await CallAsync(AIFunctionFactory.Create((CancellationToken token) => { token.Register(() => throw new InvalidOperationException("cleanup")); return ""; }, "get_weather"), FakeOpenCode.SessionId);

        await Assert.That(_trace[^1]).IsEqualTo("close");
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Error)).IsEqualTo(1);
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
    [Arguments(null, false, "execute=deny *_get_weather=ask?", false)]
    [Arguments("*_get_weather=allow", false, "*_get_weather=allow execute=deny", true)]
    [Arguments("*_get_?eather=deny", false, "*_get_?eather=deny execute=deny", false)]
    [Arguments("*_other=allow", true, "*_other=allow execute=deny", false)]
    [Arguments("*_get_weather=ask", false, "*_get_weather=ask execute=deny *_get_weather=ask?", false)]
    [Arguments("*_get_weather=ask *=allow", false, "*_get_weather=ask *=allow execute=deny *_get_weather=ask?", false)]
    [Arguments("*_get_weather=ask APP_*=allow", false, "*_get_weather=ask APP_*=allow execute=deny *_get_weather=ask?", false)]
    [Arguments("execute=deny **=allow", true, "execute=deny **=allow execute=deny", false)]
    [Arguments("execute=deny *_get_weather=ask?", false, null, false)]
    [Arguments("*_get_weather=allow *=deny", false, null, false)]
    [Arguments("*=deny *=allow", false, "*=deny *=allow execute=deny *_get_weather=ask?", false)]
    [Arguments("APP_*=deny", false, "APP_*=deny execute=deny *_get_weather=deny", false)]
    [Arguments("*_get_weather=deny APP_*=allow", false, "*_get_weather=deny APP_*=allow execute=deny *_get_weather=deny", false)]
    public async Task RunAsync_Should_Complete_The_Sessions_Rules(string? existing, bool withoutApproval, string? expected, bool warns)
    {
        Offered([], [Prefix + "_get_weather"]);
        ExistingRules(existing);
        IReadOnlyList<PermissionRule>? sent = null;
        _fake.Session.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => { sent = call.Arg<SessionUpdateRequest>().Permissions.Value; return new SessionUpdateResponse { Status = 204 }; });
        await using var agent = Agent(withoutApproval ? Weather() : new ApprovalRequiredAIFunction(Weather()));

        await agent.RunAsync("hello");

        await Assert.That(sent is null ? null : string.Join(' ', sent.Select(rule => $"{(rule.Action.StartsWith(Prefix, StringComparison.Ordinal) ? "*" + rule.Action[Prefix.Length..] : rule.Action)}={rule.Effect}{(rule.Resource == "*" ? "" : rule.Resource)}"))).IsEqualTo(expected);
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Warning)).IsEqualTo(warns ? 1 : 0);
    }

    [Test]
    [Arguments("*_get_weather", "get_stock")]
    [Arguments("*", "")]
    public async Task RunAsync_Should_Not_Serve_A_Function_That_The_Sessions_Rules_Deny(string denied, string served)
    {
        Offered([], [Prefix + "_get_stock"]);
        ExistingRules(denied + "=deny");
        _fake.OnPrompt(prompt => [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("answer"), TurnEvents.Succeeded()]);
        await using var agent = Agent(Weather(), AIFunctionFactory.Create(() => 7, "get_stock"));

        var response = await agent.RunAsync("hello");

        await Assert.That(response.Text).IsEqualTo("answer");
        await Assert.That(string.Join(' ', _connected?.Tools.Select(tool => tool.Name) ?? [])).IsEqualTo(served);
    }

    [Test]
    [Arguments("offered")]
    [Arguments("creation failed")]
    [Arguments("failed")]
    [Arguments("cancelled")]
    [Arguments("left behind")]
    [Arguments("failed after the connection")]
    public async Task RunAsync_Should_Wait_In_A_Helper_Session_For_Code_Mode_And_Delete_It(string scenario)
    {
        using var cancellation = new CancellationTokenSource();
        SessionCreateRequest? request = null;
        var helper = Substitute.For<SessionClient>();
        var reads = 0;
        _fake.Sessions.CreateSessionAsync(Arg.Any<SessionCreateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            request = call.Arg<SessionCreateRequest>();
            _fake.Sessions.GetSessionClient(request.Id.Value!).Returns(helper); // The run names it.
            return scenario == "creation failed" ? throw new OpenCodeTransportException("connection lost")
                : new SessionCreateResponse { Status = 200, Session = FakeOpenCode.SessionInfo(request.Id.Value!, parentId: null) };
        });
        _fake.Experimental.GetSessionContextUsageAsync(Arg.Is<string>(id => id != FakeOpenCode.SessionId), Arg.Any<ExperimentalSessionContextUsageRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            _trace.Add("helper");
            if (scenario == "failed") { throw new OpenCodeTransportException("connection lost"); }
            if (scenario == "cancelled") { await cancellation.CancelOnWorkerAsync(); call.Arg<CancellationToken>().ThrowIfCancellationRequested(); }
            if (scenario == "failed after the connection" && reads == 2) { throw new OpenCodeTransportException("connection lost"); }
            return FakeOpenCode.ContextUsage(++reads == 2 ? [] : [Prefix + "_get_weather"]); // The first one is the previous run's.
        });
        helper.RemoveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ => scenario == "left behind"
            ? Task.FromException<SessionRemoveResponse>(new OpenCodeTransportException("connection lost")) : Task.FromResult(new SessionRemoveResponse { Status = 204 }));
        ExistingRules("execute=allow");
        await using var agent = Agent(Weather());
        var session = await agent.CreateSessionAsync(FakeOpenCode.SessionId);

        Exception? error = null;
        try { await agent.RunAsync("hello", session, cancellationToken: cancellation.Token); }
        catch (Exception failure) { error = failure; }

        await Assert.That(error?.GetType()).IsEqualTo(scenario switch
        {
            "failed" or "creation failed" or "failed after the connection" => typeof(OpenCodeTransportException),
            "cancelled" => typeof(OperationCanceledException),
            _ => null,
        });
        if (error is null || scenario == "failed after the connection") { await Assert.That(_trace).IsEquivalentTo(["helper", "helper", "connect", "helper", "close"], CollectionOrdering.Matching); }
        await helper.Received(1).RemoveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Is<CancellationToken>(token => token.CanBeCanceled));
        await Assert.That(request?.Permissions.Value?.Select(rule => (rule.Action, rule.Effect))).IsEquivalentTo(
            [("*", PermissionEffect.Deny), (Prefix + "_*", PermissionEffect.Allow)], CollectionOrdering.Matching);
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Warning)).IsEqualTo(scenario == "left behind" ? 1 : 0);
    }

    [Test]
    [Arguments("*=ask")]
    [Arguments("*_get_weather=ask")]
    [Arguments("get_weather=ask", "get_weather")]
    [Arguments("get_weather=deny", "get_weather")]
    [Arguments("get_*=ask", "get_*")]
    [Arguments("get_weather=ask", "get_weather", "get.weather")]
    public async Task Agent_Should_Warn_About_A_Rule_For_The_Plain_Name_Of_A_Function(string rule, string? named = null, string function = "get_weather")
    {
        await using var agent = new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Tools = [AIFunctionFactory.Create(() => "", function)], Permissions = Rules(rule) }, loggerFactory: _logger);

        (LogLevel, string)[] expected = named is null ? [] : [(LogLevel.Warning, $"The permission rule '{named}' does not hold for the application's function '{function}'. For the function, write '*_get_weather'.")];
        await Assert.That(_logger.Entries).IsEquivalentTo(expected);
    }

    [Test]
    public async Task AsAIAgent_Should_Refuse_Two_Tools_With_The_Same_Name()
    {
        await Assert.That(() => _fake.Client.AsAIAgent(tools: [Weather(), AIFunctionFactory.Create(() => "", "Get weather")]))
            .Throws<ArgumentException>().WithMessageContaining("Two tools have the name 'Get_weather'", StringComparison.Ordinal);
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

    private OpenCodeAgent Agent(params AIFunction[] tools) => new(_fake.Client, tools: tools, loggerFactory: _logger)
    {
        PreviousRunLimit = TimeSpan.FromHours(1),
        ConnectTools = options =>
        {
            _trace.Add("connect");
            _connected = options;
            return new Connection(() => _trace.Add("close"));
        },
    };

    /// <summary>Rules as <c>action=effect</c>, for every resource, or with a <c>?</c> after them for that resource.</summary>
    private static PermissionRule[]? Rules(string? rules) => rules?.Split(' ').Select(rule => rule.Split('=')).Select(parts =>
        new PermissionRule { Action = parts[0], Resource = parts[1] is [.., '?'] ? "?" : "*", Effect = new PermissionEffect(parts[1].TrimEnd('?')) }).ToArray();

    private void ExistingRules(string? existing) =>
        _fake.Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new SessionResponse
        {
            Status = 200,
            Session = FakeOpenCode.SessionInfo(FakeOpenCode.SessionId, parentId: null) with
            {
                Permissions = Rules(existing),
            },
        });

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
}
#pragma warning restore OPENCODE001
