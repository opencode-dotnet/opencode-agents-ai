using Microsoft.Agents.AI.Workflows;

namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>Tells the page what the tests said.</summary>
internal sealed class TestsRan(int round, bool isRight, IReadOnlyList<string> failed, string output) : WorkflowEvent(output)
{
    public int Round => round;

    public bool IsRight => isRight;

    public IReadOnlyList<string> Failed => failed;
}
