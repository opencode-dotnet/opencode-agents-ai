using System.Collections.Concurrent;
using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Turns;

public sealed class RunCancellationTests : IDisposable
{
    private static readonly string[] Steps = ["cancel-inbox:prompt", "interrupt", "jobs", "cancel-job:child", "cancel-job:code", "cancel-job:shell"];
    private readonly FakeOpenCode _fake = new();
    private readonly ConcurrentQueue<string> _trace = new();
    private readonly RecordingLogger _logger = new();
    private string? _failure;

    public void Dispose() => _logger.Dispose();

    [Test]
    [Arguments("cancel-inbox:prompt")]
    [Arguments("interrupt")]
    [Arguments("jobs")]
    [Arguments("cancel-job:child")]
    public async Task CancelAsync_Should_Stop_The_Turn_And_The_Runs_Jobs_Whatever_Fails(string failure)
    {
        ArrangeSweep(failure);

        await Cancellation().CancelAsync(delivered: true);

        await Assert.That(_trace).IsEquivalentTo(failure == "jobs" ? Steps.Take(3) : Steps, CollectionOrdering.Matching);
        await Assert.That(_logger.Entries.Count).IsEqualTo(1);
    }

    [Test]
    public async Task CancelAsync_Should_Leave_The_Session_Alone_When_The_Prompt_Was_Still_Queued()
    {
        ArrangeSweep();

        await Cancellation().CancelAsync(delivered: false);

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

        await Cancellation(double.MaxValue).CancelAsync(delivered: false);

        await Assert.That(_trace).IsEquivalentTo(Steps, CollectionOrdering.Matching);
    }

    private RunCancellation Cancellation(double admittedAt = 100) => new(_fake.Client, new RunPrompt(FakeOpenCode.SessionId, "prompt", admittedAt), TimeSpan.FromHours(1), _logger);

    private void ArrangeSweep(string? failure = null)
    {
        _failure = failure;
        _fake.Session.CancelInboxAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("cancel-inbox:" + call.Arg<string>(), new SessionInboxCancelResponse { Status = 204 }, call.Arg<CancellationToken>()));
        _fake.Session.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("interrupt",
                new SessionInterruptResponse { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } }, call.Arg<CancellationToken>()));
#pragma warning disable OPENCODE001 // The SDK marks its job list and job cancellation as experimental.
        _fake.Experimental.ListJobsAsync(Arg.Is<ExperimentalJobListRequest>(request => request.SessionId == FakeOpenCode.SessionId && request.Descendants == true),
                Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("jobs", new ExperimentalJobListResponse
            {
                Status = 200,
                Jobs = [TurnEvents.SubagentJob("old", "owner", "old-child", 99, JobStatus.Running),
                    TurnEvents.SubagentJob("child", "owner", "child-session", 100, JobStatus.Running),
                    TurnEvents.CodeModeJob("code", FakeOpenCode.SessionId, 101), TurnEvents.ShellJob("shell", "owner", 102, JobStatus.Running),
                    TurnEvents.ShellJob("persistent", "owner", 102, JobStatus.Running, persistent: true), TurnEvents.ShellJob("finished", "owner", 102, JobStatus.Completed),
                    TurnEvents.ImageJob("image", "owner", 100, JobStatus.Running), TurnEvents.UnknownJob("future")],
            }, call.Arg<CancellationToken>()));
        _fake.Experimental.CancelJobAsync(Arg.Any<string>(), Arg.Is<ExperimentalJobCancelRequest>(request => request.Quiet == true),
                Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => Record("cancel-job:" + call.Arg<string>(), new ExperimentalJobCancelResponse { Status = 204 }, call.Arg<CancellationToken>()));
#pragma warning restore OPENCODE001
    }

    /// <summary>A step that no limit can stop would hold the caller, so it is not recorded.</summary>
    private Task<T> Record<T>(string step, T response, CancellationToken token)
    {
        if (token.CanBeCanceled) { _trace.Enqueue(step); }
        if (step != _failure) { return Task.FromResult(response); }
        // The application can dispose its client while the run stops.
        return Task.FromException<T>(step == "interrupt" ? new ObjectDisposedException(nameof(OpenCodeClient)) : new OpenCodeTransportException("cleanup failed: " + step));
    }
}
