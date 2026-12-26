using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenCode.Agents.AI.Tools;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Permissions;

/// <summary>Puts the application's permission rules, and those that its functions need, into the session.</summary>
internal static class SessionRules
{
    /// <summary>Returns the rules that count for the run and those of before, or null when the application asks for none.</summary>
    public static async Task<AppliedRules?> ApplyAsync(OpenCodeClient client, string sessionId, IReadOnlyList<PermissionRule>? wanted,
        AgentTools tools, ILogger logger, CancellationToken cancellationToken)
    {
        if (wanted is not { Count: > 0 } && tools.Functions.Count == 0) { return null; }
        var session = client.Sessions.GetSessionClient(sessionId);
        var info = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session;
        var existing = info.Permissions ?? [];
        var merged = wanted is { Count: > 0 } ? Merge(existing, wanted, sessionId, tools) : existing;
        var rules = tools.CompleteRules(sessionId, merged, logger);
        if (tools.Agent?.CompleteRules(sessionId, merged, NullLogger.Instance) is { } forAgent)
        {
            // A second turn of the run finds the rules of the first one in the session. A crash can have left the one of such a function, too.
            tools.RunRules = [.. tools.RunRules, .. rules.Where(rule => !forAgent.Contains(rule) || (rule.Effect == PermissionEffect.Allow && tools.IsRunFunction(sessionId, rule.Action)))];
        }

        if (wanted is { Count: > 0 }) { rules = WithoutRepetition(rules); }
        if (!rules.SequenceEqual(existing))
        {
            await session.UpdateAsync(new SessionUpdateRequest { Permissions = rules }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        return new AppliedRules(info with { Permissions = rules }, existing);
    }

    /// <summary>Takes back the rules that only a run needed.</summary>
    public static async Task WithdrawAsync(SessionClient session, IReadOnlyList<PermissionRule> added, CancellationToken cancellationToken)
    {
        var rules = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session.Permissions ?? [];
        await session.UpdateAsync(new SessionUpdateRequest { Permissions = rules.Where(rule => !added.Contains(rule)).ToList() }, cancellationToken: cancellationToken).ConfigureAwait(false);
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
