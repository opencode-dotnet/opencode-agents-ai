using Microsoft.Extensions.Logging;

namespace OpenCode.Agents.AI;

internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Warning, "The function '{Function}' requires approval, but the permission rule '{Rule}' allows it, so it runs without asking.")]
    public static partial void ApprovalOverridden(this ILogger logger, string function, string rule);

    [LoggerMessage(2, LogLevel.Error, "The function '{Function}' failed. The model got a general error message.")]
    public static partial void FunctionFailed(this ILogger logger, Exception error, string function);

    [LoggerMessage(3, LogLevel.Warning, "The session '{Session}', which only waited for the agent's functions, could not be deleted.")]
    public static partial void HelperSessionLeft(this ILogger logger, Exception? error, string session);

    [LoggerMessage(4, LogLevel.Error, "A function's own reaction to its cancellation failed after the run.")]
    public static partial void FunctionCancellationFailed(this ILogger logger, Exception error);
}
