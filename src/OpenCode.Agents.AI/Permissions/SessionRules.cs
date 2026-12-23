using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCode.Agents.AI.Tools;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Permissions;

/// <summary>Puts the application's permission rules, and those that its functions need, into the session.</summary>
internal static class SessionRules
{
    /// <summary>Returns the session with the rules that count for the run, or null when the application asks for none.</summary>
    public static async Task<SessionInfo?> ApplyAsync(OpenCodeClient client, string sessionId, IReadOnlyList<PermissionRule>? wanted,
        AgentTools tools, ILogger logger, CancellationToken cancellationToken)
    {
        if (wanted is not { Count: > 0 } && tools.Functions.Count == 0) { return null; }
        var session = client.Sessions.GetSessionClient(sessionId);
        var info = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session;
        var existing = info.Permissions ?? [];
        var rules = tools.CompleteRules(sessionId, wanted is { Count: > 0 } ? Merge(existing, wanted, sessionId, tools) : existing, logger);
        if (wanted is { Count: > 0 }) { rules = WithoutRepetition(rules); }
        if (tools.Answer is { } answer) { answer.HasRule = rules.Exists(rule => tools.IsAnswer(sessionId, rule.Action)); }
        if (!rules.SequenceEqual(existing))
        {
            await session.UpdateAsync(new SessionUpdateRequest { Permissions = rules }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return info with { Permissions = rules };
    }

    /// <summary>Takes back the rule that a run needed only for its answer.</summary>
    public static async Task WithdrawAsync(SessionClient session, string action, CancellationToken cancellationToken)
    {
        var rules = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session.Permissions ?? [];
        await session.UpdateAsync(new SessionUpdateRequest { Permissions = rules.Where(rule => rule.Action != action).ToList() }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Puts the application's rules at the end, where they win over the others, unless they are there already.</summary>
    private static IReadOnlyList<PermissionRule> Merge(IReadOnlyList<PermissionRule> existing, IReadOnlyList<PermissionRule> wanted, string sessionId, AgentTools tools)
    {
        wanted = WithoutRepetition(wanted);
        // The rules for the functions follow the application's, so those of an earlier run do too.
        for (var end = existing.Count; end >= wanted.Count; end--)
        {
            var start = existing.Take(end).ToArray();
            if (start.Skip(end - wanted.Count).SequenceEqual(wanted) && tools.CompleteRules(sessionId, start, NullLogger.Instance).SequenceEqual(existing)) { return existing; }
        }

        return WithoutRepetition([.. existing, .. wanted]);
    }

    /// <summary>Keeps the last of equal rules. The last rule that matches decides, so the ones before it never do.</summary>
    private static List<PermissionRule> WithoutRepetition(IEnumerable<PermissionRule> rules)
    {
        var seen = new HashSet<PermissionRule>();
        var kept = rules.Reverse().Where(seen.Add).ToList();
        kept.Reverse();
        return kept;
    }
}
