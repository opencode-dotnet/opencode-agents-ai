using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Answers;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tools;

/// <summary>The application's own functions, under the names that OpenCode gives them.</summary>
internal sealed class AgentTools
{
    /// <summary>The tool of Code Mode, and the action of its permission: the model writes a script, which calls the other tools.</summary>
    public const string CodeModeAction = "execute";

    /// <summary>
    /// OpenCode runs a scheduled script without anybody to ask, and then an ask rule for every resource counts as allowed.
    /// One for a certain resource still holds. The resource of these functions is always <c>*</c>, which <c>?</c> matches as well.
    /// </summary>
    private const string AlwaysAsks = "?";

    /// <summary>Without case: on Windows a permission for one name also counts for a name that differs in case only.</summary>
    private readonly Dictionary<string, AIFunction> _functions = [with(StringComparer.OrdinalIgnoreCase)];

    public AgentTools(IEnumerable<AIFunction>? tools)
    {
        foreach (var function in tools ?? [])
        {
            var name = Normalize(function.Name);
            if (_functions.ContainsKey(name)) { throw new ArgumentException($"Two tools have the name '{name}'. Case makes no difference.", nameof(tools)); }
            _functions.Add(name, function);
        }
    }

    public IReadOnlyDictionary<string, AIFunction> Functions => _functions;

    /// <summary>The function that takes the run's answer, when the caller asked for a form.</summary>
    public StructuredAnswer? Answer { get; private init; }

    /// <summary>The functions of a run that has more than the agent.</summary>
    /// <exception cref="ArgumentException">Two of them have the same name.</exception>
    public AgentTools With(params IReadOnlyList<AIFunction> functions) => new([.. _functions.Values, .. functions]) { Answer = functions.OfType<StructuredAnswer>().FirstOrDefault(), Agent = Agent ?? this };

    /// <summary>The agent's own functions, when these are the ones of a run that has more.</summary>
    public AgentTools? Agent { get; private init; }

    /// <summary>The rules that are in the session only for this run. After a crash they are still there.</summary>
    public IReadOnlyList<PermissionRule> RunRules { get; set; } = [];

    public IEnumerable<FunctionCallContent> CallsForCaller => _functions.Values.OfType<CallerFunction>().SelectMany(function => function.Calls);

    public bool IsRunFunction(string name) => _functions.TryGetValue(Normalize(name), out var function) && function is RunFunction && function.Name == name;

    /// <summary>Whether this is what OpenCode calls a function of the run itself.</summary>
    public bool IsRunFunction(string sessionId, string offeredName) => DisplayName(sessionId, offeredName) is var name && name != offeredName && IsRunFunction(name);

    /// <summary>
    /// Names the connection of a session's functions. OpenCode puts the name before each function's own name and offers
    /// the functions to every session in the directory, so each session has its own name, and keeps it in every run.
    /// </summary>
    public static string ConnectionName(string sessionId)
    {
        // FNV-1a: short, and the same in every process. An application can choose IDs that differ in one place only.
        var hash = sessionId.Aggregate(14695981039346656037, (value, c) => unchecked((value ^ c) * 1099511628211));
        return $"app_{hash >> 24:x10}";
    }

    /// <summary>Returns the function's own name for a name that the model used. OpenCode tells tools apart by case, too.</summary>
    public string DisplayName(string sessionId, string offeredName)
    {
        var prefix = ConnectionName(sessionId) + "_";
        return offeredName.StartsWith(prefix, StringComparison.Ordinal) && _functions.TryGetValue(offeredName[prefix.Length..], out var function) && offeredName == prefix + Normalize(function.Name)
            ? function.Name
            : offeredName;
    }

    /// <summary>
    /// Returns the name for a callback that decides by it. OpenCode, an MCP server or a plugin can have a tool with the name of a function, for example
    /// <c>edit</c>. A callback that allows its function must not allow that one with it, and it cannot tell them apart. So that one is refused.
    /// </summary>
    /// <param name="sessionId">The run's session.</param>
    /// <param name="offeredName">What OpenCode calls it.</param>
    /// <param name="logger">Gets the advice to give the function another name.</param>
    /// <param name="outcome">What became of the call that has the name.</param>
    /// <exception cref="OpenCodeToolException">It is not the function, but has its name.</exception>
    public string NameToDecideBy(string sessionId, string offeredName, ILogger logger, string outcome = "was refused")
    {
        var name = DisplayName(sessionId, offeredName);
        if (name != offeredName || !_functions.TryGetValue(Normalize(offeredName), out var function) || function is RunFunction) { return name; }
        logger.NameTaken(offeredName, outcome, function.Name);
        throw new OpenCodeToolException($"'{offeredName}' {outcome}, because the application has a function of its own with this name.");
    }

    /// <summary>Returns the name that the model uses for a function's own name. Any other name stays as it is.</summary>
    public string ModelName(string sessionId, string name) =>
        _functions.FirstOrDefault(function => function.Value.Name == name).Key is { } key ? OfferedName(sessionId, key) : name;

    /// <summary>Whether the model calls the functions through a script, because the application wants it so.</summary>
    public static bool UsesCodeMode(IReadOnlyList<PermissionRule> rules) => DecidingRule(rules, CodeModeAction)?.Effect != PermissionEffect.Deny;

    /// <summary>Whether a session's rules make OpenCode always ask before it runs the function, or say on purpose that it need not.</summary>
    public static bool IsDecided(string sessionId, string name, IReadOnlyList<PermissionRule> rules) =>
        DecidingRule(rules, OfferedName(sessionId, name)) is { } own && (own.Effect != PermissionEffect.Ask || own.Resource == AlwaysAsks);

    public static string OfferedName(string sessionId, string name) => $"{ConnectionName(sessionId)}_{name}";

    public static bool RequiresApproval(AIFunction function) => function.GetService<ApprovalRequiredAIFunction>() is not null;

    /// <summary>Warns about each rule that fits a function's own name, but not the longer one with which OpenCode compares it. It asks nobody and stops nothing.</summary>
    public void WarnAboutPlainNames(IReadOnlyList<PermissionRule> rules, ILogger logger)
    {
        foreach (var (name, function) in _functions)
        {
            foreach (var rule in rules.Where(rule => (Fits(rule, function.Name) || Fits(rule, name)) && !Fits(rule, OfferedName("", name)))) { logger.RuleMissesFunction(rule.Action, function.Name, name); }
        }

        static bool Fits(PermissionRule rule, string action) => Matches(rule.Action.ToUpperInvariant(), action.ToUpperInvariant());
    }

    /// <summary>Returns the session's rules, followed by those that the functions need and that are not there yet.</summary>
    public List<PermissionRule> CompleteRules(string sessionId, IReadOnlyList<PermissionRule> existing, ILogger logger)
    {
        List<PermissionRule> rules = [.. existing];
        if (_functions.Count == 0) { return rules; }
        // Nobody else can offer a function of this name, so the rule opens nothing else. It goes when the run has ended.
        rules.AddRange(_functions.Where(item => item.Value is RunFunction && IsDenied(existing, OfferedName(sessionId, item.Key))).Select(item => Rule(OfferedName(sessionId, item.Key), PermissionEffect.Allow)));
        if (_functions.Values.All(function => function is StructuredAnswer)) { return rules; }
        // Without this rule the model gets no tool with the function's name. It writes a script for one tool, `execute`, that calls the function.
        if (DecidingRule(existing, CodeModeAction) is null) { rules.Add(Rule(CodeModeAction, PermissionEffect.Deny)); }

        foreach (var (name, function) in _functions)
        {
            if (!RequiresApproval(function)) { continue; }
            var offered = OfferedName(sessionId, name);
            var own = DecidingRule(existing, offered);
            if (own is null && IsDenied(existing, offered)) { rules.Add(Rule(offered, PermissionEffect.Deny)); }
            else if (own is null || (own.Effect == PermissionEffect.Ask && own.Resource != AlwaysAsks)) { rules.Add(Rule(offered, PermissionEffect.Ask, AlwaysAsks)); }
            else if (own.Effect == PermissionEffect.Allow) { logger.ApprovalOverridden(function.Name, own.Action); }
        }

        return rules;
    }

    private static PermissionRule Rule(string action, PermissionEffect effect, string resource = "*") => new() { Action = action, Resource = resource, Effect = effect };

    /// <summary>
    /// The last rule that matches decides. The result is null when no rule does, or one that allows or asks for every action, which
    /// says nothing about this one. OpenCode ignores case on Windows only, so a rule that matches in another case counts as none.
    /// </summary>
    private static PermissionRule? DecidingRule(IReadOnlyList<PermissionRule> rules, string action)
    {
        var last = LastMatch(rules, action, ignoreCase: true);
        var saysNothing = last is not null && last.Effect != PermissionEffect.Deny && last.Action.Trim('*', '?', ' ').Length == 0;
        return last is null || saysNothing || !Matches(last.Action, action) ? null : last;
    }

    /// <summary>Whether OpenCode denies the action on Windows or elsewhere. The function then stays closed everywhere.</summary>
    public static bool IsDenied(IReadOnlyList<PermissionRule> rules, string action) =>
        LastMatch(rules, action, ignoreCase: true)?.Effect == PermissionEffect.Deny || LastMatch(rules, action, ignoreCase: false)?.Effect == PermissionEffect.Deny;

    private static PermissionRule? LastMatch(IReadOnlyList<PermissionRule> rules, string action, bool ignoreCase) =>
        rules.LastOrDefault(rule => Matches(rule.Resource, "*")
            && (ignoreCase ? Matches(rule.Action.ToUpperInvariant(), action.ToUpperInvariant()) : Matches(rule.Action, action)));

    /// <summary>OpenCode's wildcards: <c>*</c> stands for any text and <c>?</c> for one character. A last <c> *</c> can be missing.</summary>
    private static bool Matches(string pattern, string text) =>
        Matches(pattern.EndsWith(" *", StringComparison.Ordinal) ? pattern.AsSpan(0, pattern.Length - 2) : pattern.AsSpan(), text.AsSpan());

    private static bool Matches(ReadOnlySpan<char> pattern, ReadOnlySpan<char> text)
    {
        if (pattern.IsEmpty) { return text.IsEmpty; }
        if (pattern[0] == '*') { return Matches(pattern[1..], text) || (!text.IsEmpty && Matches(pattern, text[1..])); }
        return !text.IsEmpty && (pattern[0] == '?' || pattern[0] == text[0]) && Matches(pattern[1..], text[1..]);
    }

    /// <summary>OpenCode replaces the same characters in a tool's name.</summary>
    public static string Normalize(string name) =>
        string.Concat(name.Select(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-' ? c : '_'));
}
