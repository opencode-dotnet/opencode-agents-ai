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

    private static HookCallbacks Callbacks(OpenCodeHooks hooks) => new(hooks, name => name.StartsWith("app_1_", StringComparison.Ordinal) ? name["app_1_".Length..] : name, name => name);

    private static async Task<string> AskAsync(HookCallbacks callbacks, string name, string content) =>
        JsonSerializer.Serialize(await callbacks.AskAsync(new BridgeHook("1", name, Json(content)), CancellationToken.None), BridgeJson.Default.HookAnswer);

    private static JsonElement Json(string text) => JsonSerializer.Deserialize<JsonElement>(text);
}
