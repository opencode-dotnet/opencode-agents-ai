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

    [LoggerMessage(4, LogLevel.Error, "An own reaction of a function or a hook to its cancellation failed after the run.")]
    public static partial void FunctionCancellationFailed(this ILogger logger, Exception error);

    [LoggerMessage(5, LogLevel.Warning, "The run stopped early, but a request to stop its work on the server failed. The session '{Session}' can still be working.")]
    public static partial void StopFailed(this ILogger logger, Exception error, string session);

    [LoggerMessage(6, LogLevel.Warning, "The MCP server '{Server}' {Problem}, so the run goes on without its tools. OpenCode's list of MCP servers has the reason.")]
    public static partial void McpServerNotUsable(this ILogger logger, string server, string problem);

    [LoggerMessage(7, LogLevel.Error, "The hook '{Hook}' failed, so the call was refused. The model got a general text.")]
    public static partial void HookFailed(this ILogger logger, Exception error, string hook);

    [LoggerMessage(8, LogLevel.Warning, "The run could not release its hooks. The session's tools are refused until a run with hooks goes on with it.")]
    public static partial void HooksNotReleased(this ILogger logger, Exception error);

    [LoggerMessage(9, LogLevel.Warning, "The rule for '{Action}' was only for one run, and it could not be removed from the session '{Session}'. It holds there until you remove it.")]
    public static partial void RunRuleLeft(this ILogger logger, Exception error, string session, string action);

    [LoggerMessage(10, LogLevel.Warning, "OpenCode asked whether it may search the web, and nobody answers that here, so the session '{Session}' goes on without the search. To allow searches, set \"websearch\": {{ \"provider\": \"random\" }} in OpenCode's configuration, or answer in OnFormRequest.")]
    public static partial void WebSearchNotAllowed(this ILogger logger, string session);

    [LoggerMessage(11, LogLevel.Warning, "The OpenCode server was started again and does not go on with the {Kind} '{Job}' that the run had started in the background. The run does not wait for it.")]
    public static partial void JobDied(this ILogger logger, string kind, string job);

    [LoggerMessage(12, LogLevel.Error, "The hook '{Hook}' failed, so OpenCode went on as without it.")]
    public static partial void HookIgnored(this ILogger logger, Exception error, string hook);

    [LoggerMessage(13, LogLevel.Warning, "'{Action}' of OpenCode {Outcome}, because the application's function '{Function}' has the same name and a callback could take one for the other. Give the function another name.")]
    public static partial void NameTaken(this ILogger logger, string action, string outcome, string function);

    [LoggerMessage(14, LogLevel.Warning, "The version of OpenCode is '{Version}', so nobody knows whether it is new enough. This package needs {Oldest} or newer.")]
    public static partial void VersionUnknown(this ILogger logger, string version, Version oldest);

    [LoggerMessage(15, LogLevel.Warning, "The run ended before its prompt, and its permission rules could not be taken back from the session '{Session}'. They hold there until you remove them.")]
    public static partial void RulesLeft(this ILogger logger, Exception error, string session);

    [LoggerMessage(16, LogLevel.Warning, "The MCP server '{Server}' asks for input, and the run leaves that to other clients: the tool that it runs can belong to '{Server}' or to '{Other}', and another session uses '{Server}' at the same time. Rename one of the two servers, so that neither name begins like the other.")]
    public static partial void FormOriginUnclear(this ILogger logger, string server, string other);

    [LoggerMessage(17, LogLevel.Warning, "The permission rule '{Rule}' does not hold for the application's function '{Function}'. For the function, write '*_{Name}'.")]
    public static partial void RuleMissesFunction(this ILogger logger, string rule, string function, string name);

    [LoggerMessage(18, LogLevel.Warning, "These run options have no effect on an OpenCode agent: {Options}. The log names each of them only once for an agent.")]
    public static partial void RunOptionsUnused(this ILogger logger, string options);

    [LoggerMessage(19, LogLevel.Warning, "The instructions of a run could not be taken back from the session '{Session}'. They hold there until the next run that has instructions.")]
    public static partial void InstructionsLeft(this ILogger logger, Exception error, string session);

    [LoggerMessage(20, LogLevel.Warning, "The agent waits for the whole answer instead of working in the background, because this lives in the application and OpenCode would not reach it there: {Reasons}. The log says so only once for an agent.")]
    public static partial void NotInBackground(this ILogger logger, string reasons);
}
