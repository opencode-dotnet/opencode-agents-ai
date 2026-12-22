using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>Brings a continued session to the application's directory.</summary>
internal static class SessionDirectory
{
    /// <summary>OpenCode's project for every directory outside a repository.</summary>
    private const string NoProject = "global";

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
        if (info.Location.Directory == wanted.Directory || (wanted.Project.Id != NoProject && wanted.Project.Id == info.ProjectId)) { return; }

        // A session that somebody else is using finishes that turn first, and the wait ends when it has moved.
        await session.MoveAsync(new SessionMoveRequest { Directory = wanted.Directory, Delivery = SessionInboxDelivery.Queue }, cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning disable OPENCODE001 // The SDK marks its session wait as experimental.
        await client.Experimental.WaitForSessionAsync(sessionId, cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore OPENCODE001
    }
}
