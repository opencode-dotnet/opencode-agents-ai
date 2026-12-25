using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>Plays a model for the first bug, for people without a login. Its answers are prepared; OpenCode, the tools, the tests and the workflow are real.</summary>
internal static class PreparedModel
{
    private const string Path = "/prepared/v1";

    /// <summary>The model runs in this app, so the agent brings its own endpoint. That needs the bridge in the copy of the shop.</summary>
    public static Action<OpenCodeAgentOptions> Use(string app) => options =>
    {
        options.InstallBridge = true;
        options.Model = new ModelRef { ProviderId = "prepared", Id = "answers" };
        options.Providers = new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal)
        {
            ["prepared"] = new() { Package = "@opencode/ai/providers/openai-compatible", BaseUrl = new Uri(app.TrimEnd('/') + Path), ApiKey = "none", Models = new Dictionary<string, ConfigModel>(StringComparer.Ordinal) { ["answers"] = new() } },
        };
    };

    public static void MapPreparedModel(this WebApplication app) => app.MapPost(Path + "/chat/completions", async (JsonObject request, HttpResponse response, CancellationToken token) =>
    {
        response.ContentType = "text/event-stream";
        var (tool, input, text) = Next(request);
        if (tool is not null) { await SendAsync(new JsonObject { ["tool_calls"] = new JsonArray(new JsonObject { ["index"] = 0, ["id"] = Guid.NewGuid().ToString("N"), ["type"] = "function", ["function"] = new JsonObject { ["name"] = tool, ["arguments"] = JsonSerializer.Serialize(input) } }) }, null); }
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            await SendAsync(new JsonObject { ["content"] = word + " " }, null);
            await Task.Delay(60, token);
        }

        await SendAsync([], tool is null ? "stop" : "tool_calls");
        await response.WriteAsync("data: [DONE]\n\n", token);

        async Task SendAsync(JsonObject delta, string? finish)
        {
            await response.WriteAsync($"data: {new JsonObject { ["id"] = "x", ["object"] = "chat.completion.chunk", ["created"] = 1, ["model"] = "answers", ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }) }.ToJsonString()}\n\n", token);
            await response.Body.FlushAsync(token);
        }
    });

    /// <summary>The next answer follows from what the conversation has already: how many prompts, and how many results since the last one.</summary>
    private static (string? Tool, object? Input, string Text) Next(JsonObject request)
    {
        var roles = (request["messages"]?.AsArray() ?? []).Select(message => (string?)message?["role"]).ToList();
        var tools = (request["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["function"]?["name"] ?? "").ToList();
        var (prompts, results) = (roles.Count(role => role == "user"), roles.Skip(roles.LastIndexOf("user")).Count(role => role == "tool"));
        if (tools.Count == 0) { return (null, null, "Fix a bug in the shop"); }
        if (tools.Find(name => name.EndsWith("structured_output", StringComparison.Ordinal)) is { } answer)
        {
            return results switch
            {
                0 => ("read", new { path = "Cart.cs" }, ""),
                1 => (answer, new { approved = true, remarks = new[] { "The discount is subtracted once now.", "It begins at 100, as the tests want." } }, ""),
                _ => (null, null, "Done."),
            };
        }

        return (prompts, results) switch
        {
            (1, 0) => ("read", new { path = "Cart.cs" }, ""),
            (1, 1) => ("edit", new { path = "Cart.cs", oldString = "total - Discount(total) - Discount(total);", newString = "total - Discount(total);" }, ""),
            (1, _) => (null, null, "The discount was subtracted twice. Now it is subtracted once."),
            (_, 0) => ("edit", new { path = "Cart.cs", oldString = "total > 100", newString = "total >= 100" }, ""),
            _ => (null, null, "The discount begins at 100 now, not only above it."),
        };
    }
}
