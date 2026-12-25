using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;

namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>Plain .NET code between two agents: it runs the tests, and no model can talk it round. Failed tests go back to the writer, at most three times.</summary>
internal sealed partial class TestStep(string folder, string failed, string passed) : ChatProtocolExecutor("Test", new ChatProtocolExecutorOptions { AutoSendTurnToken = false })
{
    private const int MaxRounds = 3;
    private int _round;

    protected override async ValueTask TakeTurnAsync(List<ChatMessage> messages, IWorkflowContext context, bool? emitEvents, CancellationToken cancellationToken = default)
    {
        using var tests = Process.Start(new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet", "test --no-ansi --no-progress") { WorkingDirectory = folder, RedirectStandardOutput = true, UseShellExecute = false })
            ?? throw new InvalidOperationException("The .NET SDK did not start.");
        string output;
        try
        {
            output = await tests.StandardOutput.ReadToEndAsync(cancellationToken);
            await tests.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            tests.Kill(entireProcessTree: true);
            throw;
        }

        var isRight = tests.ExitCode == 0;
        await context.AddEventAsync(new TestsRan(++_round, isRight, [.. FailedTest().Matches(output).Select(match => match.Groups["name"].Value)], output), cancellationToken);

        // The next agent gets only this, and the token lets it begin.
        var next = isRight || _round == MaxRounds ? passed : failed;
        await context.SendMessageAsync(new List<ChatMessage> { new(ChatRole.User, $"The tests {(isRight ? "passed" : "failed")}:\n{output}") }, next, cancellationToken);
        await context.SendMessageAsync(new TurnToken(emitEvents), next, cancellationToken);
    }

    [GeneratedRegex(@"^failed (?<name>\w+)", RegexOptions.Multiline | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex FailedTest();
}
