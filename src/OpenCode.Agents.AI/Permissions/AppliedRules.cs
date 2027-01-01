using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Permissions;

/// <summary>What the run has done to the session's rules.</summary>
/// <param name="Session">The session with the rules that count for the run.</param>
/// <param name="Before">The rules that it had before.</param>
/// <param name="Lasting">The rules that it would have without those for the run's additions. They stay after the run.</param>
/// <param name="Additions">The rules for the run's additions, without those that are also the application's own. The session can have had one before.</param>
internal sealed record AppliedRules(SessionInfo Session, IReadOnlyList<PermissionRule> Before, IReadOnlyList<PermissionRule> Lasting, IReadOnlyList<PermissionRule> Additions)
{
    /// <summary>Whether the session has to change when the run ends. The run can also have moved a rule that the session had before.</summary>
    public bool IsTemporary => !Lasting.SequenceEqual(Session.Permissions ?? []);
}
