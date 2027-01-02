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
    /// <param name="client">The client of the run.</param>
    /// <param name="sessionId">The run's session.</param>
    /// <param name="additions">What only the run needs, for the servers, skills and agents that the bridge adds.</param>
    /// <param name="wanted">The application's own rules. They come after <paramref name="additions"/>, so they win.</param>
    /// <param name="tools">The application's functions.</param>
    /// <param name="logger">Gets a rule that lets a function run without its approval.</param>
    /// <param name="cancellationToken">The run's token.</param>
    public static async Task<AppliedRules?> PlanAsync(OpenCodeClient client, string sessionId, IReadOnlyList<PermissionRule> additions, IReadOnlyList<PermissionRule>? wanted,
        AgentTools tools, ILogger logger, CancellationToken cancellationToken)
    {
        var own = wanted ?? [];
        if (additions.Count + own.Count + tools.Functions.Count == 0) { return null; }
        var info = (await client.Sessions.GetSessionClient(sessionId).GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session;
        var existing = info.Permissions ?? [];
        PermissionRule[] all = [.. additions, .. own];
        var rules = Complete(all, logger);
        if (tools.Agent?.CompleteRules(sessionId, With(all), NullLogger.Instance) is { } forAgent)
        {
            // A second turn of the run finds the rules of the first one in the session. A crash can have left the one of such a function, too.
            tools.RunRules = [.. tools.RunRules, .. rules.Where(rule => !forAgent.Contains(rule) || (rule.Effect == PermissionEffect.Allow && tools.IsRunFunction(sessionId, rule.Action)))];
        }

        return new AppliedRules(info with { Permissions = rules }, existing, additions.Count == 0 ? rules : Complete(own, NullLogger.Instance), [.. additions.Except(own)]);

        // Without rules to add, the session's own stay exactly as they are.
        IReadOnlyList<PermissionRule> With(IReadOnlyList<PermissionRule> added) => added.Count == 0 ? existing : Merge(existing, added, sessionId, tools);
        List<PermissionRule> Complete(IReadOnlyList<PermissionRule> added, ILogger log) => tools.CompleteRules(sessionId, With(added), log) is var complete && added.Count == 0 ? complete : WithoutRepetition(complete);
    }

    /// <summary>Writes the rules, unless the session has them already. OpenCode can have them also when this fails.</summary>
    public static async Task WriteAsync(OpenCodeClient client, AppliedRules? applied, CancellationToken cancellationToken)
    {
        if (applied is not { Session: { Permissions: { } rules } session } || rules.SequenceEqual(applied.Before)) { return; }
        await client.Sessions.GetSessionClient(session.Id).UpdateAsync(new SessionUpdateRequest { Permissions = rules.ToList() }, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Takes back the rules for the run's additions. The session is then as if the run had none, also with rules that somebody has added behind them.
    /// When somebody has changed the run's own rules, those for the additions go. One that the session had before comes first, where it beats no other rule.
    /// </summary>
    public static async Task WithdrawAdditionsAsync(SessionClient session, AppliedRules applied, CancellationToken cancellationToken)
    {
        var now = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session.Permissions ?? [];
        var during = applied.Session.Permissions ?? [];
        PermissionRule[] left = now.Take(during.Count).SequenceEqual(during) ? [.. applied.Lasting, .. now.Skip(during.Count)] : [.. now.Where(rule => applied.Additions.Contains(rule) && applied.Before.Contains(rule)), .. now.Where(rule => !applied.Additions.Contains(rule))];
        if (!left.SequenceEqual(now)) { await session.UpdateAsync(new SessionUpdateRequest { Permissions = left }, cancellationToken: cancellationToken).ConfigureAwait(false); }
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
