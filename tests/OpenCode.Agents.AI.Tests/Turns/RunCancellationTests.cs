using System.Collections.Concurrent;
using System.Text.Json;
using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Turns;

public sealed class RunCancellationTests : IDisposable
{
    private static readonly string[] Steps = ["cancel-inbox:prompt", "interrupt", "jobs", "cancel-job:child", "cancel-job:code", "cancel-job:shell",
        "cancel-job:image", "cancel-job:video", "active"];
    private readonly FakeOpenCode _fake = new();
    private readonly ConcurrentQueue<string> _trace = new();
    private readonly ConcurrentDictionary<string, SessionActive> _active = new(StringComparer.Ordinal) { ["other"] = Running() };
    private readonly RecordingLogger _logger = new();
    /// <summary>A step without a token that can end it is not recorded.</summary>
    private readonly CancellationTokenSource _never = new();
    private string? _failure;

    public void Dispose()
    {
        _logger.Dispose();
        _never.Dispose();
    }

    [Test]
    [Arguments("cancel-inbox:prompt")]
    [Arguments("interrupt")]
    [Arguments("jobs")]
    [Arguments("cancel-job:child")]
    public async Task CancelAsync_Should_Stop_The_Turn_And_The_Runs_Jobs_Whatever_Fails(string failure)
    {
        ArrangeSweep(failure);

        await Cancellation(_never.Token).CancelAsync(delivered: true, []);

        await Assert.That(_trace).IsEquivalentTo(failure == "jobs" ? Steps.Take(3) : Steps, CollectionOrdering.Matching);
        await Assert.That(_logger.Entries.Count).IsEqualTo(1);
    }

    [Test]
    public async Task CancelAsync_Should_Leave_The_Session_Alone_When_The_Prompt_Was_Still_Queued()
    {
        ArrangeSweep();

        await Cancellation(_never.Token).CancelAsync(delivered: false, []);

        await Assert.That(_trace).IsEquivalentTo(["cancel-inbox:prompt"], CollectionOrdering.Matching);
        await Assert.That(_logger.Entries).IsEmpty();
    }

    /// <summary>The admission time is not known when the answer to the prompt request was lost.</summary>
    [Test]
    public async Task CancelAsync_Should_Stop_The_Turn_When_The_Prompt_Was_Delivered_Unseen()
    {
        ArrangeSweep();
        _fake.Session.GetMessageAsync("prompt", Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionMessageResponse { Status = 200, Message = TurnEvents.StoredUser("prompt") with { Time = new SessionMessageUserTime { Created = 100 } } });

        await Cancellation(_never.Token, double.MaxValue).CancelAsync(delivered: false, []);

        await Assert.That(_trace).IsEquivalentTo(Steps, CollectionOrdering.Matching);
    }

    /// <summary>A subagent that works again after its report has no job. OpenCode wakes the parent when it stops, with or without a job.</summary>
    [Test]
    [Arguments(null, null, "")]
    [Arguments("child-session", null, "interrupt:child-session wait:child-session active interrupt wait:ses_test active")]
    [Arguments(FakeOpenCode.SessionId, null, "interrupt wait:ses_test active")]
    [Arguments("done-child", null, "interrupt:done-child wait:done-child active interrupt wait:ses_test active")]
    [Arguments("old-child", null, "")]
    [Arguments("child", null, "interrupt:child wait:child active interrupt wait:ses_test active")]
    [Arguments("child", "interrupt:child", "interrupt:child active")]
    [Arguments("child", "wait:child", "interrupt:child wait:child active")]
    [Arguments("child", "active", "")]
    public async Task CancelAsync_Should_Stop_The_Subagents_That_Work_Without_A_Job(string? working, string? failure, string expected)
    {
        ArrangeSweep(failure);
        if (working is not null) { _active[working] = Running(); }
        foreach (var id in new[] { "child", "child-session", "done-child", "old-child" }) { ArrangeSubagent(id); }
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            if ("wait:" + call.Arg<string>() != failure)
            {
                _active.TryRemove(call.Arg<string>(), out _);
                if (call.Arg<string>() != FakeOpenCode.SessionId) { _active[FakeOpenCode.SessionId] = Running(); }
            }
            return Record("wait:" + call.Arg<string>(), new ExperimentalSessionWaitResponse { Status = 204 }, call.Arg<CancellationToken>());
        });
#pragma warning restore OPENCODE001

        await Cancellation(_never.Token).CancelAsync(delivered: true, ["child"]);

        await Assert.That(string.Join(' ', _trace)).IsEqualTo((string.Join(' ', Steps) + " " + expected).TrimEnd());
        await Assert.That(_logger.Entries.Count).IsEqualTo(failure is null ? 0 : 1);
        if (failure is not null) { await Assert.That(_logger.Entries[0].Message).Contains(failure == "active" ? "'ses_test'" : "'child'"); }
    }

    /// <summary>OpenCode's wait goes on into the turn that a report starts, so the parent's own wait would last as long as that turn.</summary>
    [Test]
    public async Task CancelAsync_Should_Interrupt_The_Parent_Again_While_Its_Wait_Goes_On()
    {
        ArrangeSweep();
        ArrangeSubagent("child");
        _active["child"] = Running();
        _active[FakeOpenCode.SessionId] = Running();
        var parentWaits = 0;
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var id = call.Arg<string>();
            if (id == FakeOpenCode.SessionId && Interlocked.Increment(ref parentWaits) == 1) { await HoldAsync<bool>(call.Arg<CancellationToken>()); }
            _active.TryRemove(id, out _);
            return new ExperimentalSessionWaitResponse { Status = 204 };
        });
#pragma warning restore OPENCODE001

        using var guard = new CancellationTokenSource(TimeSpan.FromMinutes(1)); // Only ends a hang.
        await Cancellation(guard.Token).CancelAsync(delivered: true, ["child"]);

        await Assert.That(_active.Keys).IsEquivalentTo(["other"]);
        await Assert.That(_trace.Count(step => step == "interrupt")).IsEqualTo(3).Because("the turn, the first round, and the turn of the report");
        await Assert.That(_logger.Entries).IsEmpty();
    }

    [Test]
    public async Task CancelAsync_Should_Stop_The_Other_Sessions_When_A_Subagent_Is_Gone()
    {
        ArrangeSweep();
        ArrangeSubagent("child");
        _fake.AddSession("gone", FakeOpenCode.SessionId).InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionInterruptResponse>(new OpenCodeApiException("not found", 404, null, null)));
        _active["gone"] = Running();
        _active["child"] = Running();
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _active.TryRemove(call.Arg<string>(), out _);
            if (call.Arg<string>() == "child") { _active[FakeOpenCode.SessionId] = Running(); }
            return new ExperimentalSessionWaitResponse { Status = 204 };
        });
#pragma warning restore OPENCODE001

        await Cancellation(_never.Token).CancelAsync(delivered: true, ["gone", "child"]);

        await Assert.That(_active.Keys).IsEquivalentTo(["other", "gone"]);
        await Assert.That(_logger.Entries).IsEmpty();
    }

    [Test]
    public async Task CancelAsync_Should_Take_Back_The_Reports_Of_The_Subagents_It_Stopped()
    {
        ArrangeSweep();
        ArrangeSubagent("child");
        ArrangeSubagent("child-session");
        _fake.Session.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new SessionInboxListResponse
        {
            Status = 200,
            Inbox = [Report("stopped", "child", "cancelled"), Report("result", "child-session", "completed"), Report("foreign", "old-child", "cancelled"),
                Report("shell", "child", "cancelled", source: "shell"), TurnEvents.QueuedWake("plain", FakeOpenCode.SessionId), Report("nested", "child-session", "cancelled")],
        });

        await Cancellation(_never.Token).CancelAsync(delivered: true, ["child"]);

        await Assert.That(_trace.Skip(Steps.Length)).IsEquivalentTo(["cancel-inbox:stopped", "cancel-inbox:nested"], CollectionOrdering.Matching);
    }

    [Test]
    public async Task CancelAsync_Should_Give_Up_When_The_Time_Is_Up()
    {
        ArrangeSweep();
        ArrangeSubagent("child");
        _active["child"] = Running();
        using var limit = new CancellationTokenSource();
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
        _fake.Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            // The time is up while the run waits, however long the steps before took.
            limit.CancelAfter(TimeSpan.Zero);
            return HoldAsync<ExperimentalSessionWaitResponse>(call.Arg<CancellationToken>());
        });
#pragma warning restore OPENCODE001

        await Cancellation(limit.Token).CancelAsync(delivered: true, ["child"]);

        await Assert.That(_trace.Skip(Steps.Length)).IsEquivalentTo(["interrupt:child"], CollectionOrdering.Matching);
        await Assert.That(_logger.Entries.Count).IsEqualTo(1);
    }

    private static async Task<T> HoldAsync<T>(CancellationToken token)
    {
        var endless = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = token.Register(() => endless.TrySetCanceled(token));
        return await endless.Task;
    }

    private static SessionInboxSynthetic Report(string id, string childId, string state, string source = "subagent") => TurnEvents.QueuedWake(id, FakeOpenCode.SessionId) with
    {
        Payload = new SessionInboxSyntheticPayload
        {
            Text = "report",
            Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            {
                ["source"] = JsonSerializer.SerializeToElement(source),
                ["childID"] = JsonSerializer.SerializeToElement(childId),
                ["state"] = JsonSerializer.SerializeToElement(state),
            },
        },
    };

    private void ArrangeSubagent(string id) =>
        _fake.AddSession(id, FakeOpenCode.SessionId).InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("interrupt:" + id, Interrupted(), call.Arg<CancellationToken>()));

    private static SessionActive Running() => new() { Type = "running" };

    private static SessionInterruptResponse Interrupted() => new() { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } };

    private RunCancellation Cancellation(CancellationToken limit, double admittedAt = 100) => new(_fake.Client, new RunPrompt(FakeOpenCode.SessionId, "prompt", admittedAt), _logger, limit);

    private void ArrangeSweep(string? failure = null)
    {
        _failure = failure;
        _fake.Session.CancelInboxAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("cancel-inbox:" + call.Arg<string>(), new SessionInboxCancelResponse { Status = 204 }, call.Arg<CancellationToken>()));
        _fake.Session.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("interrupt", Interrupted(), call.Arg<CancellationToken>()));
        _fake.Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call => Record("active",
            new SessionActiveResponse { Status = 200, Active = new Dictionary<string, SessionActive>(_active, StringComparer.Ordinal) }, call.Arg<CancellationToken>()));
#pragma warning disable OPENCODE001 // The SDK marks its job list and job cancellation as experimental.
        _fake.Experimental.ListJobsAsync(Arg.Is<ExperimentalJobListRequest>(request => request.SessionId == FakeOpenCode.SessionId && request.Descendants == true),
                Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("jobs", new ExperimentalJobListResponse
            {
                Status = 200,
                Jobs = [TurnEvents.SubagentJob("old", "owner", "old-child", 99, JobStatus.Running),
                    TurnEvents.SubagentJob("child", "owner", "child-session", 100, JobStatus.Running),
                    TurnEvents.SubagentJob("done", "owner", "done-child", 100, JobStatus.Completed),
                    TurnEvents.CodeModeJob("code", FakeOpenCode.SessionId, 101), TurnEvents.ShellJob("shell", "owner", 102, JobStatus.Running),
                    TurnEvents.ShellJob("persistent", "owner", 102, JobStatus.Running, persistent: true), TurnEvents.ShellJob("finished", "owner", 102, JobStatus.Completed),
                    TurnEvents.ImageJob("image", "owner", 100, JobStatus.Running), TurnEvents.VideoJob("video", "owner", 100, JobStatus.Running),
                    TurnEvents.ImageJob("drawn", "owner", 100, JobStatus.Completed), TurnEvents.UnknownJob("future")],
            }, call.Arg<CancellationToken>()));
        _fake.Experimental.CancelJobAsync(Arg.Any<string>(), Arg.Is<ExperimentalJobCancelRequest>(request => request.Quiet == true),
                Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("cancel-job:" + call.Arg<string>(), new ExperimentalJobCancelResponse { Status = 204 }, call.Arg<CancellationToken>()));
#pragma warning restore OPENCODE001
    }

    /// <summary>A step that no limit can stop would hold the caller, so it is not recorded.</summary>
    private Task<T> Record<T>(string step, T response, CancellationToken token)
    {
        if (token.IsCancellationRequested) { return Task.FromCanceled<T>(token); }
        if (token.CanBeCanceled) { _trace.Enqueue(step); }
        if (step != _failure) { return Task.FromResult(response); }
        // The application can dispose its client while the run stops.
        return Task.FromException<T>(step == "interrupt" ? new ObjectDisposedException(nameof(OpenCodeClient)) : new OpenCodeTransportException("cleanup failed: " + step));
    }
}
