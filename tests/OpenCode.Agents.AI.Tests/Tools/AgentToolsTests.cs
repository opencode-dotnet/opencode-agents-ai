using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Tests.Tools;

public sealed class AgentToolsTests
{
    /// <summary>OpenCode tells tools apart by case, so another plugin can offer one whose name differs in case only. A hook that allows the function must not allow that one.</summary>
    [Test]
    [Arguments("lookup", "lookup")]
    [Arguments("LOOKUP", null)]
    public async Task NameToDecideBy_Should_Be_The_Functions_Name_Only_For_The_Function(string suffix, string? expected)
    {
        var tools = new AgentTools([AIFunctionFactory.Create(() => 1, "lookup")]);
        var offered = AgentTools.OfferedName("ses_1", suffix);

        await Assert.That(tools.NameToDecideBy("ses_1", offered, NullLogger.Instance)).IsEqualTo(expected ?? offered);
    }
}
