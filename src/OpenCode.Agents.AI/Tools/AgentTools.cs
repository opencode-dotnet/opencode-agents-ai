using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tools;

/// <summary>The application's own functions, under the names that OpenCode gives them.</summary>
internal sealed class AgentTools
{
    private const string CodeModeAction = "execute";
    private const int SuffixLength = 10;

    private readonly Dictionary<string, AIFunction> _functions = new(StringComparer.Ordinal);

    public AgentTools(IEnumerable<AIFunctionDeclaration>? tools)
    {
        foreach (var tool in tools ?? [])
        {
            if (tool is not AIFunction function)
            {
                throw new ArgumentException($"The tool '{tool.Name}' is only a declaration. OpenCode cannot call a tool without its code.", nameof(tools));
            }

            // OpenCode replaces the same characters.
            var name = string.Concat(function.Name.Select(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-' ? c : '_'));
            if (_functions.ContainsKey(name)) { throw new ArgumentException($"Two tools have the name '{name}'.", nameof(tools)); }
            _functions.Add(name, function);
        }
    }

    public IReadOnlyDictionary<string, AIFunction> Functions => _functions;

    /// <summary>
    /// Names the connection of a session's functions. OpenCode puts the name before each function's own name and offers
    /// the functions to every session in the directory, so each session has its own name, and keeps it in every run.
    /// </summary>
    public static string ConnectionName(string sessionId) =>
        "app_" + (sessionId.Length > SuffixLength ? sessionId[^SuffixLength..] : sessionId);

    /// <summary>Returns the function's own name for a name that the model used.</summary>
    public string DisplayName(string sessionId, string offeredName)
    {
        var prefix = ConnectionName(sessionId) + "_";
        return offeredName.StartsWith(prefix, StringComparison.Ordinal) && _functions.TryGetValue(offeredName[prefix.Length..], out var function)
            ? function.Name
            : offeredName;
    }

    /// <summary>Returns the session's rules with those that the functions need, or null when it has them all.</summary>
    public IReadOnlyList<PermissionRule>? CompleteRules(string sessionId, IReadOnlyList<PermissionRule>? existing, ILogger logger)
    {
        var rules = (existing ?? []).ToList();
        var count = rules.Count;
        // Without this rule the model gets no tool with the function's name. It writes a script for one tool, `execute`, that calls the function.
        if (rules.TrueForAll(rule => rule.Action != CodeModeAction)) { rules.Add(Rule(CodeModeAction, PermissionEffect.Deny)); }

        foreach (var (name, function) in _functions)
        {
            if (function.GetService<ApprovalRequiredAIFunction>() is null) { continue; }
            var action = $"{ConnectionName(sessionId)}_{name}";
            // A rule for every action says nothing about this function.
            var own = existing?.LastOrDefault(rule => rule.Action.Trim('*').Length != 0 && rule.Resource == "*" && Matches(rule.Action.AsSpan(), action.AsSpan()));
            if (own is null) { rules.Add(Rule(action, PermissionEffect.Ask)); }
            else if (own.Effect == PermissionEffect.Allow) { logger.ApprovalOverridden(function.Name, own.Action); }
        }

        return rules.Count == count ? null : rules;
    }

    private static PermissionRule Rule(string action, PermissionEffect effect) => new() { Action = action, Resource = "*", Effect = effect };

    /// <summary>OpenCode's wildcards: <c>*</c> stands for any text and <c>?</c> for one character.</summary>
    private static bool Matches(ReadOnlySpan<char> pattern, ReadOnlySpan<char> action)
    {
        if (pattern.IsEmpty) { return action.IsEmpty; }
        if (pattern[0] == '*') { return Matches(pattern[1..], action) || (!action.IsEmpty && Matches(pattern, action[1..])); }
        return !action.IsEmpty && (pattern[0] == '?' || pattern[0] == action[0]) && Matches(pattern[1..], action[1..]);
    }
}
