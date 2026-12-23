using System.Text.Json;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class BridgeAgentTests
{
    [Test]
    public async Task ToJson_Should_Carry_The_Fields_Over_With_The_Names_Of_OpenCodes_Own_Agent()
    {
        var agent = new ConfigAgent
        {
            Model = ConfigModelSelection.FromConfigModelSelectionExplicit(new ConfigModelSelectionExplicit { ProviderId = "p", Model = "m", Variant = "high" }),
            Request = new ConfigAgentRequest { Body = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["x"] = JsonSerializer.SerializeToElement(1) } },
            System = "s",
            Description = "d",
            Mode = ConfigAgentMode.All,
            Hidden = false,
            Color = "#fff",
            Steps = 3,
            Permissions = [Rule("shell", "~/tool *"), Rule("edit", "a~b")],
        };

        await Assert.That(BridgeAgent.ToJson("own", agent).ToJsonString()).IsEqualTo(
            """{"model":{"providerID":"p","id":"m","variant":"high"},"body":{"x":1},"system":"s","description":"d","mode":"all","hidden":false,"color":"#fff","steps":3,"permissions":[{"action":"shell","resource":"~/tool *","effect":"deny"},{"action":"edit","resource":"a~b","effect":"deny"}]}""");
        await Assert.That(BridgeAgent.ToJson("own", new ConfigAgent()).ToJsonString()).IsEqualTo("{}");
    }

    [Test]
    [Arguments("p/m", """{"providerID":"p","id":"m"}""")]
    [Arguments("p/vendor/m#high", """{"providerID":"p","id":"vendor/m","variant":"high"}""")]
    public async Task ToJson_Should_Read_A_Model_From_A_Text_As_OpenCode_Does(string text, string expected) =>
        await Assert.That(BridgeAgent.ToJson("own", new ConfigAgent { Model = ConfigModelSelection.FromText(text) })["model"]!.ToJsonString()).IsEqualTo(expected);

    [Test]
    [Arguments("m")]
    [Arguments("/m")]
    [Arguments("p/")]
    [Arguments("p/#high")]
    public async Task ToJson_Should_Refuse_A_Text_That_Is_No_Model(string text) =>
        await Assert.That(() => BridgeAgent.ToJson("own", new ConfigAgent { Model = ConfigModelSelection.FromText(text) })).Throws<InvalidOperationException>()
            .WithMessage($"'{text}' is no model. Write it as 'provider/model' or 'provider/model#variant'.", StringComparison.Ordinal);

    public static IEnumerable<Func<(ConfigAgent Agent, string Reason)>> Unsupported()
    {
        yield return () => (new ConfigAgent { Disabled = false }, "'Disabled'");
        yield return () => (new ConfigAgent { Request = new ConfigAgentRequest { Headers = new Dictionary<string, string>(StringComparer.Ordinal) } }, "'Request.Headers', which OpenCode's API would show");
        yield return () => (new ConfigAgent { Model = ConfigModelSelection.FromUnknown(JsonSerializer.SerializeToElement(1)) }, "'Model' to something that is no model");
        yield return () => (new ConfigAgent { Mode = "sub" }, "'Mode' to 'sub', which OpenCode does not know");
        yield return () => (new ConfigAgent { Mode = default(ConfigAgentMode) }, "'Mode' to '', which OpenCode does not know");
        yield return () => (new ConfigAgent { Steps = 0 }, "'Steps' to less than one");
        yield return () => (new ConfigAgent { Permissions = [Rule("edit", "*") with { Effect = "denny" }] }, "a permission with the effect 'denny', which OpenCode does not know");
        yield return () => (new ConfigAgent { Permissions = [Rule("edit", "~/.ssh/*")] }, "a permission for '~/.ssh/*', in which OpenCode would not replace the home folder");
        yield return () => (new ConfigAgent { Permissions = [Rule("read", "$HOME/x")] }, "a permission for '$HOME/x', in which OpenCode would not replace the home folder");
    }

    [Test]
    [MethodDataSource(nameof(Unsupported))]
    public async Task ToJson_Should_Say_What_Is_Not_Passed_On(ConfigAgent agent, string reason) =>
        await Assert.That(() => BridgeAgent.ToJson("own", agent)).Throws<InvalidOperationException>().WithMessage($"The agent 'own' cannot be used: it sets {reason}.", StringComparison.Ordinal);

    private static PermissionRule Rule(string action, string resource) => new() { Action = action, Resource = resource, Effect = PermissionEffect.Deny };
}
