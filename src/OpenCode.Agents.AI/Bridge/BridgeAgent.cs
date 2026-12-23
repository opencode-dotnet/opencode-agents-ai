using System.Text.Json.Nodes;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>An agent of the application as JSON, with the names of OpenCode's own agent. OpenCode's API shows all of it.</summary>
internal static class BridgeAgent
{
    /// <exception cref="InvalidOperationException">The agent sets something that cannot be passed on.</exception>
    public static JsonObject ToJson(string id, ConfigAgent agent)
    {
        var unsupported = agent switch
        {
            { Disabled: not null } => $"'{nameof(agent.Disabled)}'",
            { Request.Headers: not null } => $"'{nameof(agent.Request)}.{nameof(agent.Request.Headers)}', which OpenCode's API would show",
            { Model.Kind: ConfigModelSelectionKind.Unknown } => $"'{nameof(agent.Model)}' to something that is no model",
            // With one of these, OpenCode could not show its list of agents to anybody.
            { Mode: { IsKnown: false } mode } => $"'{nameof(agent.Mode)}' to '{mode}', which OpenCode does not know",
            { Steps: <= 0 } => $"'{nameof(agent.Steps)}' to less than one",
            _ when agent.Permissions?.FirstOrDefault(rule => !rule.Effect.IsKnown) is { } rule => $"a permission with the effect '{rule.Effect}', which OpenCode does not know",
            // OpenCode replaces the home folder only in its configuration. A rule that never matches would allow what it should deny.
            _ when agent.Permissions?.FirstOrDefault(rule => rule.Action != "shell" && (rule.Resource is ['~', ..] || rule.Resource.StartsWith("$HOME", StringComparison.Ordinal))) is { } rule
                => $"a permission for '{rule.Resource}', in which OpenCode would not replace the home folder",
            _ => null,
        };
        return unsupported is null ? Convert(agent) : throw new InvalidOperationException($"The agent '{id}' cannot be used: it sets {unsupported}.");
    }

    private static JsonObject Convert(ConfigAgent agent) => BridgeModel.Object(
        ("model", agent.Model is { } model ? Model(model) : null),
        ("body", BridgeModel.Fields(agent.Request?.Body)),
        ("system", agent.System),
        ("description", agent.Description),
        ("mode", agent.Mode?.Value),
        ("hidden", agent.Hidden),
        ("color", agent.Color),
        ("steps", agent.Steps),
        ("permissions", agent.Permissions is { } rules ? new JsonArray([.. rules.Select(Rule)]) : null));

    private static JsonNode Rule(PermissionRule rule) => BridgeModel.Object(("action", rule.Action), ("resource", rule.Resource), ("effect", rule.Effect.Value));

    /// <summary>The text is <c>provider/model</c>, or <c>provider/model#variant</c>.</summary>
    private static JsonObject Model(ConfigModelSelection selection)
    {
        if (selection.Kind == ConfigModelSelectionKind.ConfigModelSelectionExplicit)
        {
            var model = selection.ConfigModelSelectionExplicit;
            return BridgeModel.Object(("providerID", model.ProviderId), ("id", model.Model), ("variant", model.Variant));
        }

        var provider = selection.Text.Split(['/'], 2);
        var rest = provider[^1].Split(['#'], 2);
        if (provider.Length != 2 || provider[0].Length == 0 || rest[0].Length == 0) { throw new InvalidOperationException($"'{selection.Text}' is no model. Write it as 'provider/model' or 'provider/model#variant'."); }
        return BridgeModel.Object(("providerID", provider[0]), ("id", rest[0]), ("variant", rest.ElementAtOrDefault(1)));
    }
}
