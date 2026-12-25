namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>One of the three columns of the page.</summary>
internal sealed class Step(string name, string about)
{
    public string Name => name;

    public string About => about;

    public string State { get; set; } = "Waiting";

    public double Cost { get; set; }

    public List<Round> Rounds { get; } = [];

    /// <summary>What a step does in one round: its tool calls or test results, and what it says.</summary>
    public sealed class Round
    {
        /// <summary>The agent's turn. Its updates have the same ID.</summary>
        public string? Turn { get; init; }

        public List<string> Lines { get; } = [];

        public string Text { get; set; } = "";

        /// <summary>The message that <see cref="Text"/> belongs to.</summary>
        public string? Message { get; set; }
    }
}
