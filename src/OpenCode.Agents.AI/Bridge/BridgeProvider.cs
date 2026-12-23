using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>What the bridge adds to OpenCode for a provider. OpenCode's API shows all of it, so the address, the key and the headers are not here.</summary>
internal sealed record BridgeProvider(string? Name, string Package, IReadOnlyDictionary<string, JsonElement>? Body, IReadOnlyDictionary<string, JsonObject> Models)
{
    /// <summary>
    /// The header in which each package takes its key. A package that is not here is refused: it can use a login of the server, and send that
    /// to the application's address. A server test compares the headers with those that OpenCode sends itself.
    /// </summary>
    private static string? KeyHeader(string package) => package switch
    {
        "@opencode/ai/providers/openai-compatible" or "@opencode/ai/providers/openai-compatible/responses"
            or "@opencode/ai/providers/openai" or "@opencode/ai/providers/openai/chat" or "@opencode/ai/providers/openai/responses" => "Authorization",
        "@opencode/ai/providers/anthropic" or "@opencode/ai/providers/anthropic-compatible" or "@opencode/ai/providers/azure/messages" => "x-api-key",
        "@opencode/ai/providers/google" or "@opencode/ai/providers/google/interactions" => "x-goog-api-key",
        "@opencode/ai/providers/azure" or "@opencode/ai/providers/azure/chat" or "@opencode/ai/providers/azure/responses" => "api-key",
        _ => null,
    };

    /// <exception cref="InvalidOperationException">The bridge cannot carry the provider over completely.</exception>
    public static BridgeProvider From(string id, OpenCodeProvider provider)
    {
        if (KeyHeader(provider.Package) is null)
        {
            throw Refuse(id, $"the package '{provider.Package}' is none of OpenCode's packages for OpenAI, Anthropic, Google, Azure and compatible endpoints. Another one could take a key from the server and send it to your address. Put such a provider into the server's configuration and set '{nameof(OpenCodeHooks)}.{nameof(OpenCodeHooks.OnSessionModelRequest)}'");
        }

        if (!provider.BaseUrl.IsAbsoluteUri) { throw Refuse(id, $"its address '{provider.BaseUrl}' is not absolute"); }
        return new BridgeProvider(provider.Name, provider.Package, provider.Body, provider.Models.ToDictionary(model => model.Key, model => ToJson(id, model.Key, model.Value), StringComparer.Ordinal));
    }

    /// <summary>Gives the request the address, the key and the headers of the application's provider.</summary>
    public static void Complete(SessionModelRequestHook request, OpenCodeProvider provider)
    {
        request.BaseUrl = provider.BaseUrl;
        if (provider.ApiKey is { } key && KeyHeader(provider.Package) is { } name) { request.Headers[name] = name == "Authorization" ? $"Bearer {key}" : key; }
        foreach (var header in provider.Headers ?? new Dictionary<string, string>(StringComparer.Ordinal)) { request.Headers[header.Key] = header.Value; }
    }

    private static JsonObject ToJson(string provider, string model, ConfigModel config) =>
        BridgeModel.FindUnsupported(config) is { } field ? throw Refuse(provider, $"its model '{model}' sets '{field}', which this package does not pass on. Headers belong into '{nameof(OpenCodeProvider)}.{nameof(OpenCodeProvider.Headers)}'") : BridgeModel.ToJson(config);

    private static InvalidOperationException Refuse(string id, string reason) => new($"The provider '{id}' cannot be used: {reason}.");
}
