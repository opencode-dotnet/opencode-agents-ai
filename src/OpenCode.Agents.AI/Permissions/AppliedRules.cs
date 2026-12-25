using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Permissions;

/// <summary>What the run has done to the session's rules.</summary>
/// <param name="Session">The session with the rules that count for the run.</param>
/// <param name="Before">The rules that it had before.</param>
internal sealed record AppliedRules(SessionInfo Session, IReadOnlyList<PermissionRule> Before);
