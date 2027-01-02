using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Agents.AI.Tools;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Permissions;

public sealed class SessionRulesTests
{
    private readonly FakeOpenCode _fake = new();
    private readonly List<string> _written = [];

    public SessionRulesTests()
    {
        // The session keeps the rules that the run writes, as OpenCode does.
        _fake.Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ => new SessionResponse
        {
            Status = 200,
            Session = FakeOpenCode.SessionInfo(FakeOpenCode.SessionId, parentId: null) with { Permissions = Rules(_written.LastOrDefault() ?? "") },
        });
        _fake.Session.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _written.Add(Text(call.Arg<SessionUpdateRequest>().Permissions.Value!));
            return new SessionUpdateResponse { Status = 204 };
        });
    }

    [Test]
    [Arguments("", "webfetch=deny", "webfetch=deny")]
    [Arguments("shell=deny", "webfetch=deny", "shell=deny webfetch=deny")]
    [Arguments("read=allow", "*=deny read=allow", "*=deny read=allow")]
    [Arguments("webfetch=deny webfetch=allow", "webfetch=deny", "webfetch=allow webfetch=deny")]
    [Arguments("webfetch=deny shell=allow", "webfetch=deny", "shell=allow webfetch=deny")]
    public async Task ApplyAsync_Should_Put_The_Applications_Rules_Last_And_Keep_The_Others(string existing, string wanted, string expected)
    {
        _written.Add(existing);

        var applied = await ApplyAsync(wanted);

        await Assert.That(_written[^1]).IsEqualTo(expected);
        await Assert.That(Text(applied!.Session.Permissions!)).IsEqualTo(expected);
    }

    [Test]
    [Arguments("webfetch=deny", false, "shell=ask webfetch=deny")]
    [Arguments("webfetch=deny webfetch=deny", false, "shell=ask webfetch=deny")]
    [Arguments("webfetch=deny", true, "shell=ask webfetch=deny execute=deny app=ask?")]
    [Arguments("webfetch=deny webfetch=deny", true, "shell=ask webfetch=deny execute=deny app=ask?")]
    [Arguments("*=allow", true, "shell=ask *=allow execute=deny app=ask?")]
    [Arguments("execute=deny *=allow", true, "shell=ask *=allow execute=deny app=ask?")]
    [Arguments("execute=allow", true, "shell=ask execute=allow app=ask?")]
    public async Task ApplyAsync_Should_Write_The_Rules_Once(string wanted, bool withFunction, string expected)
    {
        _written.Add("shell=ask");

        await ApplyAsync(wanted, withFunction);
        await ApplyAsync(wanted, withFunction);

        await Assert.That(_written).IsEquivalentTo(["shell=ask", expected], CollectionOrdering.Matching);
    }

    [Test]
    public async Task ApplyAsync_Should_Not_Let_The_Rules_Grow_When_Two_Agents_Take_Turns()
    {
        for (var turn = 0; turn < 3; turn++)
        {
            await ApplyAsync("webfetch=deny", withFunction: true);
            await ApplyAsync("webfetch=allow shell=deny");
        }

        await Assert.That(_written[^1]).IsEqualTo("execute=deny app=ask? webfetch=deny webfetch=allow shell=deny");
    }

    [Test]
    [Arguments(null)]
    [Arguments("")]
    public async Task ApplyAsync_Should_Not_Touch_The_Session_Without_Rules_And_Functions(string? wanted)
    {
        await Assert.That(await ApplyAsync(wanted)).IsNull();
        await _fake.Session.DidNotReceive().GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    /// <summary>A session can have rules of its own for that action, for example from an earlier function of the application.</summary>
    [Test]
    public async Task WithdrawAsync_Should_Take_Back_Only_The_Rule_That_The_Package_Adds()
    {
        _written.Add("app=ask shell=deny app=allow");

        await SessionRules.WithdrawAsync(_fake.Session, Rules("app=allow"), CancellationToken.None);

        await Assert.That(_written[^1]).IsEqualTo("app=ask shell=deny");
    }

    /// <summary>The bridge still has the agent's name when its rule goes: afterwards the rule would hold for somebody else's agent.</summary>
    [Test]
    [Arguments("", "", "", "")]
    [Arguments("subagent=allowhelper subagent=ask", "", "", "subagent=allowhelper subagent=ask")]
    [Arguments("shell=ask", "subagent=allowhelper", "", "shell=ask subagent=allowhelper")]
    [Arguments("subagent=allowhelper subagent=ask", "", "subagent=ask subagent=allowhelper read=deny", "subagent=allowhelper subagent=ask read=deny")]
    [Arguments("shell=ask", "", "read=deny shell=ask subagent=allowhelper", "read=deny shell=ask")]
    [Arguments("subagent=allowhelper subagent=ask", "", "read=deny subagent=ask subagent=allowhelper", "subagent=allowhelper read=deny subagent=ask")]
    [Arguments("subagent=allowhelper", "", "read=deny", "read=deny")]
    public async Task A_Run_Should_Take_Back_The_Rules_For_Its_Additions_Before_The_Bridge_Releases_Them(string existing, string wanted, string meanwhile, string expected)
    {
        await using var agent = Agent(Rules(wanted), out var bridge);
        _written.Add(existing);
        var released = "never";
        bridge.Before = (call, _) => released = call == "unregister" ? _written[^1] : released;
        _fake.OnPrompt(prompt =>
        {
            if (meanwhile is { Length: > 0 }) { _written.Add(meanwhile); } // Another client can change the rules during the run.
            return [TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Succeeded()];
        });

        await agent.RunAsync("hello");

        await Assert.That(_written.Any(rules => rules.Contains("subagent=allowhelper", StringComparison.Ordinal))).IsTrue();
        await Assert.That(released).IsEqualTo(expected);
    }

    /// <summary>OpenCode can have stored the rules although its answer was lost. Only the removal itself can leave one, and the caller still gets the answer of the run.</summary>
    [Test]
    [Arguments("write", "shell=ask", false)]
    [Arguments("prompt", "shell=ask", true)]
    [Arguments("removal", "shell=ask subagent=allowhelper", true)]
    public async Task A_Lost_Answer_Should_Not_Keep_A_Rule_Or_The_Registration(string lost, string left, bool registered)
    {
        await using var agent = Agent([], out var bridge);
        _written.Add("shell=ask");
        _fake.Session.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var fails = lost == (_written.Count == 1 ? "write" : "removal");
            if (lost != "removal" || !fails) { _written.Add(Text(call.Arg<SessionUpdateRequest>().Permissions.Value!)); }
            return fails ? Task.FromException<SessionUpdateResponse>(new OpenCodeTransportException(lost)) : Task.FromResult(new SessionUpdateResponse { Status = 204 });
        });
        _fake.OnPromptAnswer();
        if (lost == "prompt") { _fake.Session.PromptAsync(Arg.Any<SessionPromptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<SessionPromptResponse>(new OpenCodeTransportException(lost))); }

        if (lost == "removal") { await Assert.That((await agent.RunAsync("hello")).Text).IsEqualTo("original"); }
        else { await Assert.That(() => agent.RunAsync("hello")).Throws<OpenCodeTransportException>().WithMessage(lost, StringComparison.Ordinal); }

        await Assert.That(_written[^1]).IsEqualTo(left);
        await Assert.That(bridge.Calls.Contains("unregister", StringComparer.Ordinal)).IsEqualTo(registered);
    }

    /// <summary>An agent that adds the subagent <c>helper</c>.</summary>
    private OpenCodeAgent Agent(PermissionRule[] rules, out FakeBridge bridge)
    {
        bridge = new FakeBridge();
        _fake.Client.Rpc.Returns(bridge.Rpc);
        _fake.Client.Plugins.Returns(bridge.Plugins);
        return new OpenCodeAgent(_fake.Client, new OpenCodeAgentOptions { Agents = new Dictionary<string, ConfigAgent>(StringComparer.Ordinal) { ["helper"] = new() }, Permissions = rules });
    }

    private async Task<AppliedRules?> ApplyAsync(string? wanted, bool withFunction = false)
    {
        var applied = await SessionRules.PlanAsync(_fake.Client, FakeOpenCode.SessionId, [], wanted is null ? null : Rules(wanted),
            new AgentTools(withFunction ? [new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => 1, "f"))] : null), NullLogger.Instance, CancellationToken.None);
        await SessionRules.WriteAsync(_fake.Client, applied, CancellationToken.None);
        return applied;
    }

    private static string Function => AgentTools.OfferedName(FakeOpenCode.SessionId, "f");

    /// <summary>Writes a rule as <c>action=effect</c>, followed by its resource unless that is <c>*</c>; <c>app</c> is the agent's function.</summary>
    private static string Text(IEnumerable<PermissionRule> rules) => string.Join(' ', rules.Select(rule =>
        $"{(rule.Action == Function ? "app" : rule.Action)}={rule.Effect}{(rule.Resource == "*" ? "" : rule.Resource)}"));

    private static PermissionRule[] Rules(string? text) => [.. (text ?? "").Split(' ').Where(item => item.Length != 0).Select(item => item.Split('=')).Select(part =>
    {
        var effect = new[] { PermissionEffect.Allow, PermissionEffect.Ask, PermissionEffect.Deny }.Single(known => part[1].StartsWith($"{known}", StringComparison.Ordinal));
        var resource = part[1][$"{effect}".Length..];
        return new PermissionRule { Action = part[0] == "app" ? Function : part[0], Resource = resource.Length == 0 ? "*" : resource, Effect = effect };
    })];
}
