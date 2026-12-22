using TUnit.Core.Interfaces;

namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>OpenCode loads all its plugins for each new directory, so many tests at once would measure that.</summary>
public sealed class FewDirectories : IParallelLimit
{
    public int Limit => 4;
}
