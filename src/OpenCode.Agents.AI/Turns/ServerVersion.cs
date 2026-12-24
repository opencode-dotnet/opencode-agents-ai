using Microsoft.Extensions.Logging;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Turns;

/// <summary>Refuses an OpenCode on which parts of this package are missing without an error.</summary>
internal static class ServerVersion
{
    /// <summary>The first one with the hook <c>experimental.step</c>, on which the bridge relies.</summary>
    private static readonly Version Oldest = new(2, 6, 0);

    /// <exception cref="InvalidOperationException">The server is too old.</exception>
    public static async Task CheckAsync(OpenCodeClient client, ILogger logger, CancellationToken cancellationToken)
    {
        string name;
        try
        {
            name = (await client.Server.GetInfoAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).ServerInfo.Version;
        }
        catch (OpenCodeApiException)
        {
            // The first versions cannot tell it, and a gateway can refuse the question.
            name = "unknown";
        }

        // OpenCode's own builds from source are 0.0.0 with the name of a branch.
        if (!Version.TryParse(name.Split('-')[0], out var version) || version.Major == 0) { logger.VersionUnknown(name, Oldest); }
        else if (version < Oldest) { throw new InvalidOperationException($"OpenCode {name} is too old for this package. It needs {Oldest} or newer."); }
    }
}
