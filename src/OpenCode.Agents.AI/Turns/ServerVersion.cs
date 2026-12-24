using System.Text.Json;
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
        catch (OpenCodeException error) when (error is OpenCodeApiException { Status: 404 } or OpenCodeTransportException { InnerException: JsonException })
        {
            // OpenCode 1 answers what it does not know with its web page.
            throw new InvalidOperationException($"This OpenCode does not tell its version, like every one before 2.4.0. This package needs {Oldest} or newer.", error);
        }
        catch (OpenCodeApiException)
        {
            // A gateway can refuse the question.
            name = "unknown";
        }

        // OpenCode's own builds from source are 0.0.0 with the name of a branch.
        if (!Version.TryParse(name.Split('-')[0], out var version) || version.Major == 0) { logger.VersionUnknown(name, Oldest); }
        else if (version < Oldest) { throw new InvalidOperationException($"OpenCode {name} is too old for this package. It needs {Oldest} or newer."); }
    }
}
