using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>Brings a continued session to the application's directory.</summary>
internal static class SessionDirectory
{
    /// <summary>
    /// Moves the session when the directory belongs to another project. In its own project it stays where it is, because the model
    /// may have moved it into a worktree. OpenCode's ACP adapter has the same rule.
    /// </summary>
    public static async Task ApplyAsync(OpenCodeClient client, string sessionId, string? directory, CancellationToken cancellationToken)
    {
        if (directory is null) { return; }
        var session = client.Sessions.GetSessionClient(sessionId);
        var info = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session;
        if (info.Location.Directory == directory) { return; }
        var wanted = (await client.GetLocationAsync(new LocationRequest { Location = new LocationSelector { Directory = directory } },
            cancellationToken: cancellationToken).ConfigureAwait(false)).ResolvedLocation;
        if (!IsAbsolute(wanted.Directory)) { throw new InvalidOperationException($"The directory '{directory}' is not an absolute path on the server."); }
        if (IsSame(info.Location.Directory, wanted.Directory) || wanted.Project.Id == info.ProjectId) { return; }

        // A session that somebody else is using finishes that turn first. When that turn is interrupted instead, the move stays
        // queued until the next prompt, which is too late. The session is idle then, and OpenCode moves an idle session at once.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            await session.MoveAsync(new SessionMoveRequest { Directory = wanted.Directory, Delivery = SessionInboxDelivery.Queue }, cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
            await client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore OPENCODE001
            var now = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session.Location.Directory;
            if (!IsSame(now, info.Location.Directory)) { return; }
        }

        throw new InvalidOperationException($"Session error: the session stayed in '{info.Location.Directory}' and did not move to '{wanted.Directory}'.");
    }

    /// <summary>The server decides which system's paths count, not the one that this code runs on.</summary>
    private static bool IsAbsolute(string path) => path is ['/', ..] || IsWindows(path);

    /// <summary>Windows paths differ only in case when they name the same directory, and OpenCode keeps the case that it was given.</summary>
    private static bool IsSame(string left, string right) =>
        string.Equals(left, right, IsWindows(left) ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool IsWindows(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) || (path.Length > 2 && path[1] == ':');
}
