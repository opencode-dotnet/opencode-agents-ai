using System.Text.Json;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class HookCallbacksTests
{
    [Test]
    public async Task Before_Should_Get_The_Call_With_The_Applications_Own_Name_And_Return_What_Changed()
    {
        ToolExecuteBeforeHook? seen = null;
        var callbacks = Callbacks(new OpenCodeHooks { OnToolExecuteBefore = (call, _) => { seen = call; call.Input = Json("""{"text":"changed"}"""); return default; } });

        var answer = await AskAsync(callbacks, "tool.execute.before", """{"tool":"app_1_look","input":{"text":"original"},"codemode":true,"sessionID":"ses_child","agent":"general","messageID":"msg_1","id":"c1"}""");

        await Assert.That((seen!.Tool, seen.CodeMode, seen.SessionId, seen.Agent, seen.MessageId, seen.Id)).IsEqualTo(("look", true, "ses_child", "general", "msg_1", "c1")); // The hook has run.
        await Assert.That(answer).IsEqualTo("""{"tool":"app_1_look","input":{"text":"changed"}}""");
    }

    [Test]
    public async Task Before_Should_Send_The_Call_To_Another_Tool()
    {
        var callbacks = Callbacks(new OpenCodeHooks { OnToolExecuteBefore = (call, _) => { call.Tool = "read"; return default; } });

        var answer = await AskAsync(callbacks, "tool.execute.before", """{"tool":"shell","input":{},"codemode":false,"sessionID":"s","agent":"a","messageID":"m","id":"c"}""");

        await Assert.That(answer).IsEqualTo("""{"tool":"read","input":{}}""");
    }

    [Test]
    public async Task After_Should_Replace_The_Result_And_Keep_Its_Files()
    {
        var callbacks = Callbacks(new OpenCodeHooks
        {
            OnToolExecuteAfter = (call, _) =>
            {
                call.Result = call.Result! with { Content = [.. call.Result.Content.Select(part => part is ToolTextContent ? new ToolTextContent { Text = "***" } : part)], Output = null }; // The tool did not fail.
                return default;
            },
        });

        var answer = await AskAsync(callbacks, "tool.execute.after",
            """{"tool":"read","input":{},"codemode":false,"sessionID":"s","agent":"a","messageID":"m","id":"c","result":{"content":[{"type":"text","text":"secret"},{"type":"file","uri":"data:,x","mime":"text/plain","name":"n"}],"output":"secret","metadata":{"k":1}}}""");

        await Assert.That(answer).IsEqualTo("""{"result":{"content":[{"type":"text","text":"***"},{"type":"file","uri":"data:,x","mime":"text/plain","name":"n"}],"metadata":{"k":1}}}""");
    }

    /// <summary>Another client can send the package's own words. Only the prompt of the run itself has them hidden, and only the package's reminder goes past the hook.</summary>
    [Test]
    [Arguments("msg_run", "Hello\nANSWER", "Hello")]
    [Arguments("msg_run", "ANSWER", null)]
    [Arguments("msg_other", "Hello\nANSWER", "Hello\nANSWER")]
    [Arguments("msg_other", "ANSWER", "ANSWER")]
    public async Task Prompt_Should_Hide_The_Request_For_The_Answer_Only_In_The_Runs_Own(string message, string text, string? expected)
    {
        string? seen = null;
        var callbacks = new HookCallbacks(new OpenCodeHooks { OnSessionPrompt = (prompt, _) => { seen = prompt.Text; return default; } }, new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal), name => name, name => name, answerRequest: ("msg_run", "ANSWER"));

        var answer = await AskAsync(callbacks, "session.prompt", JsonSerializer.Serialize(new { sessionID = "s", messageID = message, text, delivery = "queue" }));

        await Assert.That(seen).IsEqualTo(expected);
        await Assert.That(Json(answer).GetProperty("prompt").GetProperty("text").GetString()).IsEqualTo(text);
    }

    [Test]
    [Arguments(false, "{}")]
    [Arguments(true, """{"error":{"message":"***"}}""")]
    public async Task After_Should_Return_An_Error_Only_When_It_Changed(bool change, string expected)
    {
        var callbacks = Callbacks(new OpenCodeHooks { OnToolExecuteAfter = (call, _) => { if (change) { call.Error = call.Error! with { Message = "***" }; } return default; } }); // The tool failed.

        await Assert.That(await AskAsync(callbacks, "tool.execute.after", """{"tool":"read","input":{},"codemode":false,"sessionID":"s","agent":"a","messageID":"m","id":"c","error":{"message":"secret"}}""")).IsEqualTo(expected);
    }

    [Test]
    [Arguments("""{"content":[]}""", "null", true)]
    [Arguments("null", """{"message":"failed"}""", true)]
    [Arguments("""{"content":[{"type":"future"}]}""", "null", false)]
    public async Task After_Should_Not_Accept_What_It_Cannot_Pass_On(string result, string error, bool swap)
    {
        var callbacks = Callbacks(new OpenCodeHooks { OnToolExecuteAfter = (call, _) => { if (swap) { (call.Result, call.Error) = (null, null); } return default; } });
        var content = "{\"tool\":\"read\",\"input\":{},\"codemode\":false,\"sessionID\":\"s\",\"agent\":\"a\",\"messageID\":\"m\",\"id\":\"c\",\"result\":" + result + ",\"error\":" + error + "}";

        // The connection turns this into a withheld result.
        await Assert.That(async () => await AskAsync(callbacks, "tool.execute.after", content)).ThrowsException();
    }

    [Test]
    public async Task Permission_Should_Be_Decided_By_The_Hook()
    {
        var seen = new List<string?>();
        var callbacks = Callbacks(new OpenCodeHooks { OnPermissionEvaluate = (permission, _) => { seen.AddRange([permission.Action, permission.Agent, permission.Source?.Id, .. permission.Resources]); permission.Effect = PermissionEffect.Deny; permission.Message = "No."; return default; } });

        var answer = await AskAsync(callbacks, "permission.evaluate", """{"sessionID":"s","action":"app_1_look","resources":["*"],"source":{"type":"tool","messageID":"m","id":"c"},"effect":"allow"}""");

        await Assert.That(seen).IsEquivalentTo(["look", null, "c", "*"], CollectionOrdering.Matching);
        await Assert.That(answer).IsEqualTo("""{"effect":"deny","message":"No."}""");
    }

    [Test]
    [Arguments("openai-compatible", "Authorization", "Bearer the-key")]
    [Arguments("anthropic", "x-api-key", "the-key")]
    [Arguments("azure/messages", "x-api-key", "the-key")]
    [Arguments("google", "x-goog-api-key", "the-key")]
    [Arguments("azure", "api-key", "the-key")]
    public async Task A_Request_To_The_Applications_Endpoint_Should_Get_Its_Address_Key_And_Headers_Before_The_Hook(string package, string header, string value)
    {
        var seen = new List<string>();
        var hooks = new OpenCodeHooks
        {
            OnSessionModelRequest = (request, _) =>
            {
                seen.AddRange([request.BaseUrl?.AbsoluteUri ?? "", request.Headers[header], request.Headers["x-tenant"], request.Kind, request.Agent, request.SessionId]);
                request.Headers["X-TENANT"] = "changed";
                return default;
            },
        };
        var callbacks = new HookCallbacks(hooks, Own("@opencode/ai/providers/" + package), name => name, name => name);

        var answer = await AskAsync(callbacks, "session.model.request", """{"sessionID":"s","agent":"a","model":{"id":"m","providerID":"own"},"kind":"title","headers":{"User-Agent":"o"},"own":true}""");

        await Assert.That(seen).IsEquivalentTo(["https://gateway.example.com/v1", value, "t", "title", "a", "s"], CollectionOrdering.Matching);
        await Assert.That(answer).IsEqualTo($$$"""{"baseURL":"https://gateway.example.com/v1","headers":{"User-Agent":"o","{{{header}}}":"{{{value}}}","X-Tenant":"changed"}}""");
    }

    /// <summary>OpenCode takes a missing address for "no change", so the request would go to the one that the hook has removed.</summary>
    [Test]
    public async Task A_Hook_Should_Not_Remove_The_Address_Of_A_Request()
    {
        var callbacks = Callbacks(new OpenCodeHooks { OnSessionModelRequest = (request, _) => { request.BaseUrl = null; return default; } });
        static string Request(string address) => $$$"""{"sessionID":"s","agent":"a","model":{"id":"m","providerID":"p"},"kind":"primary",{{{address}}}"headers":{},"own":false}""";

        await Assert.That(async () => await AskAsync(callbacks, "session.model.request", Request("\"baseURL\":\"https://old.example.com\","))).Throws<InvalidOperationException>();
        await Assert.That(await AskAsync(callbacks, "session.model.request", Request(""))).IsEqualTo("""{"headers":{}}""");
    }

    [Test]
    [Arguments("other", true, """{"baseURL":"https://other.example.com","headers":{}}""")]
    [Arguments("own", false, "refused")]
    public async Task The_Applications_Key_Should_Go_Only_To_Its_Own_Provider(string provider, bool sent, string expected)
    {
        var callbacks = new HookCallbacks(new OpenCodeHooks(), Own("@opencode/ai/providers/openai-compatible"), name => name, name => name);
        var request = $$$"""{"sessionID":"s","agent":"a","model":{"id":"m","providerID":"{{{provider}}}"},"kind":"primary","baseURL":"https://other.example.com","headers":{},"own":false}""";

        if (sent) { await Assert.That(await AskAsync(callbacks, "session.model.request", request)).IsEqualTo(expected); }
        else { await Assert.That(async () => await AskAsync(callbacks, "session.model.request", request)).Throws<OpenCodeToolException>().WithMessage(BridgeProblem.TakenText("provider", "own"), StringComparison.Ordinal); }
    }

    [Test]
    public async Task Context_Should_Give_The_Whole_Request_And_Take_Only_What_Changed()
    {
        var seen = new List<string>();
        var callbacks = Callbacks(new OpenCodeHooks { OnSessionContext = (context, _) => { seen.AddRange([context.SessionId, context.Agent, context.Model.Id]); context.Options["temperature"] = 0; context.Tools.Clear(); context.Messages.RemoveAt(0); return default; } });

        var answer = await AskAsync(callbacks, "session.context", """{"sessionID":"s","agent":"a","model":{"id":"m","providerID":"p"},"system":[{"text":"x"}],"messages":[1,{"role":"user","other":null}],"tools":{"read":{}},"options":{}}""");

        await Assert.That(seen).IsEquivalentTo(["s", "a", "m"], CollectionOrdering.Matching);
        await Assert.That(answer).IsEqualTo("""{"context":{"messages":[{"role":"user","other":null}],"tools":{},"options":{"temperature":0}}}""");
    }

    [Test]
    public async Task Retry_Should_Be_Decided_By_The_Hook()
    {
        SessionRetryHook? seen = null;
        SessionRetryDecision? proposed = null;
        var callbacks = Callbacks(new OpenCodeHooks { OnSessionRetry = (retry, _) => { (seen, proposed) = (retry, retry.Decision); retry.Decision = new SessionRetryDecision { Retry = true, Delay = TimeSpan.FromSeconds(1) }; return default; } });

        var answer = await AskAsync(callbacks, "session.retry", """{"sessionID":"s","agent":"a","model":{"id":"m","providerID":"p"},"error":{"type":"provider.auth","message":"expired","status":401},"attempt":2,"decision":{"retry":false}}""");

        await Assert.That((seen!.SessionId, seen.Agent, seen.Model.Id, seen.Error.Status, seen.Attempt)).IsEqualTo(("s", "a", "m", 401L, 2)); // The hook has run.
        await Assert.That(proposed).IsEqualTo(SessionRetryDecision.Stop);
        await Assert.That(answer).IsEqualTo("""{"decision":{"retry":true,"delay":1000}}""");
    }

    /// <summary>Also of a kind that a later OpenCode brings.</summary>
    [Test]
    public async Task Idle_Should_Tell_What_Still_Runs()
    {
        SessionIdleHook? seen = null;
#pragma warning disable OPENCODE001 // The hook is marked as experimental.
        var callbacks = Callbacks(new OpenCodeHooks { OnSessionIdle = (idle, _) => { seen = idle; return default; } });
#pragma warning restore OPENCODE001

        await AskAsync(callbacks, "session.idle", """{"sessionID":"s","background":[{"kind":"shell","sessionID":"s","shellID":"sh","command":"npm test"},{"kind":"codemode","sessionID":"child","jobID":"j"},{"kind":"subagent","sessionID":"s","childSessionID":"child","agent":"general","description":"look"},{"kind":"image","sessionID":"s","path":"a.png","model":"p/m"},{"kind":"future","sessionID":"s","size":{"x":1}}]}""");

        await Assert.That(seen!.SessionId).IsEqualTo("s"); // The hook has run.
        await Assert.That(seen.Background).IsEquivalentTo(
        [
            new SessionIdleBackground { Kind = "shell", SessionId = "s", ShellId = "sh", Command = "npm test" },
            new SessionIdleBackground { Kind = "codemode", SessionId = "child", JobId = "j" },
            new SessionIdleBackground { Kind = "subagent", SessionId = "s", ChildSessionId = "child", Agent = "general", Description = "look" },
            new SessionIdleBackground { Kind = "image", SessionId = "s", Path = "a.png", Model = "p/m" },
            new SessionIdleBackground { Kind = "future", SessionId = "s" },
        ], CollectionOrdering.Matching);
    }

    /// <summary>What a plugin of the server has added stays.</summary>
    [Test]
    public async Task Step_Should_Add_A_Message()
    {
        SessionStepHook? seen = null;
#pragma warning disable OPENCODE001 // The hook is marked as experimental.
        var callbacks = Callbacks(new OpenCodeHooks { OnSessionStep = (step, _) => { seen = step; step.Messages.Add(new("new") { Description = "shown" }); return default; } });
#pragma warning restore OPENCODE001

        var answer = await AskAsync(callbacks, "session.step", """{"sessionID":"s","first":true,"messages":[{"text":"old","metadata":{"goal":1}}]}""");

        await Assert.That((seen!.SessionId, seen.First)).IsEqualTo(("s", true)); // The hook has run.
        await Assert.That(answer).IsEqualTo("""{"messages":[{"text":"old","metadata":{"goal":1}},{"text":"new","description":"shown"}]}""");
    }

    private static Dictionary<string, OpenCodeProvider> Own(string package) => new(StringComparer.Ordinal)
    {
        ["own"] = new OpenCodeProvider
        {
            Package = package,
            BaseUrl = new Uri("https://gateway.example.com/v1"),
            ApiKey = "the-key",
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Tenant"] = "t" },
            Models = new Dictionary<string, ConfigModel>(StringComparer.Ordinal) { ["m"] = new() },
        },
    };

    private static HookCallbacks Callbacks(OpenCodeHooks hooks) => new(hooks, new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal), name => name.StartsWith("app_1_", StringComparison.Ordinal) ? name["app_1_".Length..] : name, name => name);

    private static async Task<string> AskAsync(HookCallbacks callbacks, string name, string content) =>
        JsonSerializer.Serialize(await callbacks.AskAsync(new BridgeHook("1", name, Json(content)), CancellationToken.None), BridgeJson.Default.HookAnswer);

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);
}
