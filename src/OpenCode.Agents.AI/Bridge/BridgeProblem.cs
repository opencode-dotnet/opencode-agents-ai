namespace OpenCode.Agents.AI.Bridge;

/// <summary>Why the bridge does not use something of the application.</summary>
/// <param name="Kind"><c>provider</c>, <c>agent</c>, <c>skill</c> or <c>mcp</c>.</param>
/// <param name="Id">The application's name for it.</param>
/// <param name="Reason"><c>taken</c>, <c>forbidden</c> or <c>different</c>. Anything else is the reason itself.</param>
internal sealed record BridgeProblem(string Kind, string Id, string Reason)
{
    private string Name => Kind == "mcp" ? "MCP server" : Kind;

    public string Describe() => Reason switch
    {
        "taken" => TakenText(Name, Id),
        "forbidden" => $"The policy of the OpenCode server does not allow the {Name} '{Id}'. Nothing was sent.",
        "different" => $"Another run uses the {Name} '{Id}' with another content in this directory. Give one of them another ID.",
        _ => $"OpenCode cannot use the {Name} '{Id}': {Reason}",
    };

    public static string TakenText(string kind, string id) =>
        $"The OpenCode server has {(kind is "agent" or "MCP server" ? "an" : "a")} {kind} with the ID '{id}' in this directory already{(kind == "provider" ? "" : ", or with one that differs only in upper and lower case")}, so the application's own one cannot be used there. Nothing was sent. Give it another ID.";
}
