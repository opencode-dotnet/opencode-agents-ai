using System.Text.Json.Nodes;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI;

/// <summary>Prepares an OpenCode server that the application starts.</summary>
public static class OpenCodeServerOptionsExtensions
{
    private const string ConfigurationVariable = "OPENCODE_CONFIG_CONTENT";

    /// <summary>Loads this package's bridge in the server, which the option <see cref="OpenCodeAgentOptions.Hooks"/> needs.</summary>
    /// <param name="options">The options of the server.</param>
    /// <returns>The same options.</returns>
    /// <remarks>It adds the plugin's folder beside the application to the <c>plugins</c> in <c>OPENCODE_CONFIG_CONTENT</c>, and keeps what is there.</remarks>
    /// <exception cref="InvalidOperationException">The variable has no JSON object, its <c>plugins</c> are no array, or the plugin's folder is not beside the application.</exception>
    public static OpenCodeServerOptions AddAgentBridge(this OpenCodeServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var folder = BridgeSetup.LocalFolder();
        Dictionary<string, string> environment = [with(StringComparer.Ordinal)];
        foreach (var variable in options.Environment ?? environment) { environment[variable.Key] = variable.Value; }
        // The server inherits the application's own variable unless the options replace it.
        if (!environment.TryGetValue(ConfigurationVariable, out var content)) { content = Environment.GetEnvironmentVariable(ConfigurationVariable); }
        var configuration = JsonNode.Parse(content?.Trim() is { Length: > 0 } given ? given : "{}") as JsonObject
            ?? throw new InvalidOperationException($"{ConfigurationVariable} is not a JSON object.");
        if (configuration["plugins"] is null) { configuration["plugins"] = new JsonArray(); }
        if (configuration["plugins"] is not JsonArray plugins) { throw new InvalidOperationException($"'plugins' in {ConfigurationVariable} is not a JSON array."); }
        plugins.Add((JsonNode)folder);
        environment[ConfigurationVariable] = configuration.ToJsonString();
        options.Environment = environment;
        return options;
    }
}
