using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using NSubstitute;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class HookConnectionTests : IDisposable
{
    private readonly FakeOpenCode _fake = new();
    private readonly FakeBridge _bridge = new();
    private readonly RecordingLogger _logger = new();
    private readonly ConcurrentQueue<Exception> _failures = new();
    private readonly SemaphoreSlim _failed = new(0);

    public HookConnectionTests()
    {
        _fake.Client.Rpc.Returns(_bridge.Rpc);
        _fake.Client.Plugins.Returns(_bridge.Plugins);
    }

    public void Dispose()
    {
        _failed.Dispose();
        _logger.Dispose();
    }

    [Test]
    public async Task OpenAsync_Should_Not_Call_The_Bridge_Without_A_Hook()
    {
        var connection = await OpenAsync(new OpenCodeHooks());
        await connection.DisposeAsync();

        await Assert.That(_bridge.Calls).IsEmpty();
    }

    [Test]
    public async Task OpenAsync_Should_Register_The_Hooks_That_Are_Set_And_Release_Them_At_The_End()
    {
        var connection = await OpenAsync(new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default, OnPermissionEvaluate = (_, _) => default });
        await connection.DisposeAsync();

        var id = _bridge.Registered?.GetProperty("registration").GetString();
        await Assert.That(_bridge.Registered?.GetRawText()).IsEqualTo($$"""{"registration":"{{id}}","session":"ses_test","hooks":["tool.execute.before","permission.evaluate"]}""");
        await Assert.That(_bridge.Unregistered?.GetRawText()).IsEqualTo($$"""{"registration":"{{id}}","keep":false}""");
    }

    [Test]
    public async Task A_Bridge_That_Answers_Too_Early_Should_Not_Be_Asked_Without_A_Pause()
    {
        _bridge.Hasty = true;
        var clock = Stopwatch.StartNew();
        var connection = await OpenAsync(Before((_, _) => default));
        for (var call = 0; call < 4; call++) { await Assert.That(await _bridge.Nexts.WaitAsync(FakeBridge.HangGuard)).IsTrue(); }
        var elapsed = clock.Elapsed;
        await connection.DisposeAsync();

        await Assert.That(elapsed).IsGreaterThan(BridgeSetup.Pause + BridgeSetup.Pause); // Three pauses, and timers are not exact.
    }

    [Test]
    [Arguments("a reason", "No shell here.", 0)]
    [Arguments("an error", HookConnection.FailedText, 1)]
    [Arguments("an input without a value", HookConnection.FailedText, 1)]
    public async Task A_Hook_That_Gives_No_Valid_Answer_Should_Refuse_The_Call_Once(string problem, string expected, int logged)
    {
        var calls = 0;
        await using var connection = await OpenAsync(Before((call, _) =>
        {
            calls++;
            if (problem == "a reason") { throw new OpenCodeToolException("No shell here."); }
            if (problem == "an error") { throw new InvalidOperationException("a secret"); }
            call.Input = default;
            return default;
        }));

        _bridge.Ask("1", "tool.execute.before", Call());

        await Assert.That((await _bridge.AnswerAsync()).GetRawText()).IsEqualTo(JsonSerializer.Serialize(new { refuse = expected }));
        await Assert.That(calls).IsEqualTo(1);
        await Assert.That(_logger.Entries.Count(entry => entry.Level == LogLevel.Error)).IsEqualTo(logged);
    }

    [Test]
    [Arguments("next")]
    [Arguments("answer")]
    public async Task A_Lost_Response_Should_Not_Run_A_Callback_Twice(string lost)
    {
        var calls = 0;
        var responses = 0;
        using var arrived = new SemaphoreSlim(0);
        _bridge.After = (method, _) =>
        {
            if (method != lost) { return; }
            if (Interlocked.Increment(ref responses) == 1) { throw new OpenCodeTransportException("lost"); }
            arrived.Release();
        };
        await using var connection = await OpenAsync(Before((_, _) => { calls++; return default; }));

        _bridge.Ask("1", "tool.execute.before", Call());
        await _bridge.AnswerAsync();
        _bridge.Ask("2", "tool.execute.before", Call());
        await _bridge.AnswerAsync();

        // The bridge has an answer before its response is on the way: the repeated one, and the one for the second hook.
        for (var response = 0; response < 2; response++) { await Assert.That(await arrived.WaitAsync(FakeBridge.HangGuard)).IsTrue(); }
        await Assert.That(calls).IsEqualTo(2);
        await Assert.That(_failures).IsEmpty();
    }

    [Test]
    public async Task A_Callback_That_Waits_Should_Not_Hold_Up_Another_One()
    {
        using var release = new SemaphoreSlim(0);
        await using var connection = await OpenAsync(Before(async (call, token) =>
        {
            if (call.Id == "slow") { await release.WaitAsync(token); }
            call.Tool = call.Id;
        }));

        _bridge.Ask("1", "tool.execute.before", Call("slow"));
        _bridge.Ask("2", "tool.execute.before", Call("fast"));
        var first = await _bridge.AnswerAsync();
        release.Release();
        var second = await _bridge.AnswerAsync();

        // The bridge has an answer before the connection knows that it arrived, so the hook can still be in the next few lists.
        var clock = Stopwatch.StartNew();
        do
        {
            _bridge.Ask(Guid.NewGuid().ToString("N"), "tool.execute.before", Call("later"));
            await _bridge.AnswerAsync();
        }
        while (_bridge.Have.Contains("2", StringComparer.Ordinal) && clock.Elapsed < FakeBridge.HangGuard);

        await Assert.That(_bridge.Have).DoesNotContain("2"); // So the list does not grow.
        await Assert.That(new[] { first, second }.Select(answer => answer.GetProperty("tool").GetString() ?? "")).IsEquivalentTo(["fast", "slow"], CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("the caller cancels")]
    [Arguments("the caller stops reading")]
    [Arguments("a callback that blocks its thread")]
    public async Task DisposeAsync_Should_Not_Wait_For_A_Callback(string scenario)
    {
        using var cancellation = new CancellationTokenSource();
        using var entered = new SemaphoreSlim(0);
        using var release = new SemaphoreSlim(0);
        using var blocked = new ManualResetEventSlim();
        var connection = await OpenAsync(Before((_, token) =>
        {
            entered.Release();
            if (scenario != "a callback that blocks its thread") { return new ValueTask(release.WaitAsync(token)); }
            Block(blocked);
            return default;
        }), token: cancellation.Token);
        _bridge.Ask("1", "tool.execute.before", Call());
        await entered.WaitAsync();

        if (scenario == "the caller cancels") { await cancellation.CancelOnWorkerAsync(); }
        await connection.DisposeAsync().AsTask().WaitAsync(FakeBridge.HangGuard);
        blocked.Set();

        await Assert.That(_bridge.Unregistered).IsNotNull();
        await Assert.That(_logger.Entries).IsEmpty();
        await Assert.That(_failures).IsEmpty();

        static void Block(ManualResetEventSlim blocked) => blocked.Wait();
    }

    [Test]
    public async Task DisposeAsync_Should_Let_The_Bridge_Refuse_When_The_Run_Could_Not_Stop_Its_Work()
    {
        var connection = await OpenAsync(Before((_, _) => default));

        connection.RefuseFromNowOn();
        await connection.DisposeAsync();

        await Assert.That(_bridge.Unregistered?.GetProperty("keep").GetBoolean()).IsTrue();
    }

    /// <summary>OpenCode can load the bridge again at this moment, and a registration that stays would lock the session.</summary>
    [Test]
    public async Task DisposeAsync_Should_Repeat_The_Release_Of_The_Hooks()
    {
        var failed = false;
        _bridge.Before = (method, _) =>
        {
            if (method != "unregister" || failed) { return; }
            failed = true;
            throw FakeBridge.Unavailable();
        };
        var connection = await OpenAsync(Before((_, _) => default));

        await connection.DisposeAsync();

        await Assert.That(failed).IsTrue();
        await Assert.That(_bridge.Unregistered).IsNotNull();
        await Assert.That(_logger.Entries).IsEmpty();
    }

    [Test]
    public async Task DisposeAsync_Should_Only_Log_That_The_Hooks_Were_Not_Released()
    {
        _bridge.Before = (method, _) => { if (method == "unregister") { throw new OpenCodeTransportException("gone"); } };
        var connection = await OpenAsync(Before((_, _) => default), limit: TimeSpan.Zero);

        await connection.DisposeAsync();

        await Assert.That(_logger.Entries.Single().Level).IsEqualTo(LogLevel.Warning);
    }

    [Test]
    [Arguments("the registration is lost", HookConnection.LostText)]
    [Arguments("an answer is refused", "no answer")]
    public async Task The_Run_Should_End_When_Its_Hooks_Cannot_Be_Answered_Any_More(string problem, string expected)
    {
        if (problem == "the registration is lost") { _bridge.Lost = true; }
        _bridge.Before = (method, _) => { if (method == "answer") { throw new OpenCodeApiException("no answer", 500, null, null); } };
        await using var connection = await OpenAsync(Before((_, _) => default));

        _bridge.Ask("1", "tool.execute.before", Call());
        await Assert.That(await _failed.WaitAsync(FakeBridge.HangGuard)).IsTrue();

        await Assert.That(_failures.First().Message).IsEqualTo(expected);
    }

    [Test]
    public async Task A_Hook_That_The_Package_Does_Not_Know_Should_Be_Refused()
    {
        await using var connection = await OpenAsync(Before((_, _) => default));

        _bridge.Ask("1", "future.hook", new { });

        await Assert.That((await _bridge.AnswerAsync()).GetProperty("refuse").GetString()).IsEqualTo(HookConnection.FailedText);
    }

    private static object Call(string id = "c1") => new { tool = "shell", input = new { command = "ls" }, codemode = false, sessionID = "ses_test", agent = "build", messageID = "msg_1", id };

    private static OpenCodeHooks Before(Func<ToolExecuteBeforeHook, CancellationToken, ValueTask> hook) => new() { OnToolExecuteBefore = hook };

    private Task<HookConnection> OpenAsync(OpenCodeHooks hooks, TimeSpan? limit = null, CancellationToken token = default) =>
        HookConnection.OpenAsync(new BridgeSetup(_fake.Client, install: false, limit ?? TimeSpan.FromMinutes(1)), FakeOpenCode.SessionId, new HookCallbacks(hooks, new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal), name => name, name => name), BridgeAdditionsTests.None, Fail, _logger, token);

    private void Fail(Exception error)
    {
        _failures.Enqueue(error);
        _failed.Release();
    }
}
