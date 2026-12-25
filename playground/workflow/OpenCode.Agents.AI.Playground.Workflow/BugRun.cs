using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>Runs the workflow and keeps what the page shows. There is one run at a time, and every open page shows it.</summary>
internal sealed class BugRun(OpenCodeClient client, ILogger<BugRun> logger) : IDisposable
{
    public static readonly ActivitySource Source = new("OpenCode.Agents.AI.Playground.Workflow");

    private readonly Stopwatch _clock = new();
    private CancellationTokenSource? _stop;
    private TaskCompletionSource<bool>? _answer;

    /// <summary>The page draws itself again.</summary>
    public event EventHandler? Changed;

    public IReadOnlyList<Step> Steps { get; private set; } = NewSteps();

    public bool IsRunning { get; private set; }

    public TimeSpan Elapsed => _clock.Elapsed;

    /// <summary>What an agent wants to do, while somebody has to answer.</summary>
    public string? Question { get; private set; }

    public IReadOnlyList<string> Diff { get; private set; } = [];

    public Review? Review { get; private set; }

    public string? TraceId { get; private set; }

    public string? Error { get; private set; }

    public void Start(Bug bug, Action<OpenCodeAgentOptions> useModel)
    {
        if (IsRunning) { return; }
        (Steps, Diff, Review, TraceId, Error, Question) = (NewSteps(), [], null, null, null, null);
        _stop?.Dispose();
        _stop = new CancellationTokenSource();
        _clock.Restart();
        IsRunning = true;
        _ = RunAsync(bug, useModel, _stop.Token);
    }

    public void Answer(bool allow) => _answer?.TrySetResult(allow);

    public Task StopAsync() => _stop?.CancelAsync() ?? Task.CompletedTask;

    public void Dispose() => _stop?.Dispose();

    private static Step[] NewSteps() =>
    [
        new("Write", "OpenCode agent. May edit, and asks before each change. Cannot see the tests."),
        new("Test", "Plain .NET code. It runs dotnet test, and no model can talk it round."),
        new("Review", "Second OpenCode agent. May read, never edit."),
    ];

    private async Task RunAsync(Bug bug, Action<OpenCodeAgentOptions> useModel, CancellationToken token)
    {
        using var activity = Source.StartActivity("Fix a bug");
        TraceId = activity?.TraceId.ToString();
        var answer = new StringBuilder();
        try
        {
            using var shop = await ShopCopy.CreateAsync(bug, logger, token);
            var workflow = BugWorkflow.Build(client, shop.Folder, useModel, AskAsync);
            await using var run = await InProcessExecution.RunStreamingAsync(workflow, new ChatMessage(ChatRole.User, bug.Task + " Repair it."), cancellationToken: token);
            await run.TrySendMessageAsync(new TurnToken(emitEvents: true));
            await foreach (var happened in run.WatchStreamAsync(token))
            {
                switch (happened)
                {
                    case AgentResponseUpdateEvent said:
                        answer.Append(Show(said.ExecutorId, said.Update));
                        break;
                    case TestsRan tests:
                        Show(tests);
                        Diff = await shop.DiffAsync(token);
                        break;
                    case WorkflowErrorEvent { Exception: { } error }:
                        throw error;
                }

                Draw();
            }

            Review = JsonSerializer.Deserialize<Review>(answer.ToString(), JsonSerializerOptions.Web);
            StepOf("Review").State = "Done";
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Error = "Stopped.";
        }
        catch (Exception error)
        {
            logger.RunFailed(error);
            Error = error.GetBaseException().Message; // The workflow puts its own exception around the one that says why.
        }

        (Question, IsRunning) = (null, false);
        _clock.Stop();
        Draw();
    }

    private void Draw() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Puts a piece of an agent's turn into its column, and returns the reviewer's answer.</summary>
    private string Show(string executor, AgentResponseUpdate update)
    {
        var step = StepOf(executor);
        if (step.Rounds.Count == 0 || step.Rounds[^1].Turn != update.ResponseId)
        {
            step.State = "Working";
            step.Rounds.Add(new Step.Round { Turn = update.ResponseId });
        }

        var round = step.Rounds[^1];
        foreach (var call in update.Contents.OfType<FunctionCallContent>()) { round.Lines.Add($"{call.Name} {Path.GetFileName((Input(call, "path") ?? Input(call, "pattern"))?.ToString())}"); }
        if (update.AdditionalProperties?.TryGetValue("Cost", out double cost) is true) { step.Cost += cost; }
        if (step.Name == "Review") { return update.Text; }
        // Each message takes the place of the one before, so the last one stays: what the writer did.
        if (update.Text.Length > 0) { (round.Text, round.Message) = ((round.Message == update.MessageId ? round.Text : "") + update.Text, update.MessageId); }
        // The writer's turn has ended, and the tests begin.
        if (update.FinishReason == ChatFinishReason.Stop) { (step.State, StepOf("Test").State) = ("Done", "Working"); }
        return "";
    }

    private void Show(TestsRan tests)
    {
        var (step, round) = (StepOf("Test"), new Step.Round { Text = tests.IsRight ? "All tests passed." : "" });
        round.Lines.AddRange(tests.Failed.Select(name => "✗ " + name));
        step.Rounds.Add(round);
        step.State = tests.IsRight ? "Passed" : "Failed";
    }

    /// <summary>OpenCode waits until somebody has answered on the page.</summary>
    private async ValueTask<SessionPermissionReplyRequest> AskAsync(PermissionRequest request, CancellationToken token)
    {
        _answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Question = $"{request.Action} {string.Join(", ", request.Resources)}";
        Draw();
        var allowed = await _answer.Task.WaitAsync(token);
        Question = null;
        Draw();
        return new SessionPermissionReplyRequest { Decision = allowed ? PermissionReply.Once : PermissionReply.Reject, Message = allowed ? null : "The user does not want this change." };
    }

    private static object? Input(FunctionCallContent call, string name) => call.Arguments?.TryGetValue(name, out var value) is true ? value : null;

    private Step StepOf(string executor) => Steps.First(step => executor.StartsWith(step.Name, StringComparison.Ordinal));
}
