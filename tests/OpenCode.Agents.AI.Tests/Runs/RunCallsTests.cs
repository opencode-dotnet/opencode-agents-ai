using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Runs;
using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Tests.Runs;

public sealed class RunCallsTests
{
    /// <summary>Microsoft's workflow drops the call before the next agent reads the conversation, so only the text brings the reason there.</summary>
    [Test]
    [Arguments("handoff_to_1", "It was taken twice.", "Done.", "\n\nIt was taken twice.")]
    [Arguments("handoff_to_1", " It was taken twice. ", "", "It was taken twice.")]
    [Arguments("handoff_to_1", "It was taken twice.", "Look: It was taken twice.\n", null)]
    [Arguments("handoff_to_1", " ", "Done.", null)]
    [Arguments("handoff_to_1", null, "Done.", null)]
    [Arguments("get_place", "It was taken twice.", "Done.", null)]
    public async Task Take_Should_Write_The_Reason_Of_A_Handover_Once(string name, string? reason, string written, string? expected)
    {
        var function = new CallerFunction(AIFunctionFactory.CreateDeclaration(name, "", JsonElement.Parse("""{"type":"object"}""")));
        var calls = new RunCalls(new AgentTools([]).With(function));
        calls.WithoutOwnCalls(new AgentResponseUpdate(ChatRole.Assistant, "It was taken twice.") { MessageId = "earlier" });
        calls.WithoutOwnCalls(new AgentResponseUpdate(ChatRole.Assistant, written) { MessageId = "last" });
        await function.InvokeAsync(new AIFunctionArguments(StringComparer.Ordinal) { ["reasonForHandoff"] = reason });

        var taken = calls.Take();

        await Assert.That(taken.OfType<TextContent>().SingleOrDefault()?.Text).IsEqualTo(expected);
        await Assert.That(taken[^1]).IsTypeOf<FunctionCallContent>();
    }
}
