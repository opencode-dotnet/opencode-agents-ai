namespace OpenCode.Agents.AI.Playground.Workflow;

internal static partial class Log
{
    [LoggerMessage(1, LogLevel.Error, "The workflow failed.")]
    public static partial void RunFailed(this ILogger logger, Exception error);

    [LoggerMessage(2, LogLevel.Warning, "The copy of the shop in {Folder} could not be deleted.")]
    public static partial void ShopStays(this ILogger logger, Exception error, string folder);
}
