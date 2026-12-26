using Microsoft.Extensions.AI;

namespace OpenCode.Agents.AI.Tools;

/// <summary>
/// A function that the run itself needs and that does nothing in the application. So no rule hides it, nobody is asked about it, and a subagent
/// cannot call it.
/// </summary>
internal abstract class RunFunction : AIFunction;
