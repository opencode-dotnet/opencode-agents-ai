using OpenCode.Agents.AI.Telemetry;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Telemetry;

public sealed class RunTagsTests
{
    private const string CostTag = "opencode.cost";

    [Test]
    public async Task Session_Should_Set_The_Conversation_Id()
    {
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start("session");

        new RunTags(activity).Session(FakeOpenCode.SessionId);

        KeyValuePair<string, object?>[] expected = [new("gen_ai.conversation.id", FakeOpenCode.SessionId)];
        await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(
            expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task Step_Should_Set_The_Model_And_Its_Provider()
    {
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start("step");
        var tags = new RunTags(activity);

        tags.Step(new ModelRef { Id = "model_a", ProviderId = "provider_a" });
        tags.Step(new ModelRef { Id = "model_b", ProviderId = "provider_b" });

        KeyValuePair<string, object?>[] expected = [new("gen_ai.response.model", "model_b"), new("opencode.model.provider_id", "provider_b")];
        await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(.01, .02, .03)]
    [Arguments(0d, 0d, 0d)]
    public async Task Cost_Should_Add_Up_Across_Steps(double first, double second, double total)
    {
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start("cost");
        var tags = new RunTags(activity);

        tags.Cost(first);
        var firstTags = activity.TagObjects.ToArray();
        tags.Cost(second);

        KeyValuePair<string, object?>[] expectedFirst = [new(CostTag, first)];
        KeyValuePair<string, object?>[] expectedTotal = [new(CostTag, total)];
        await Assert.That(firstTags).IsEquivalentTo(expectedFirst, CollectionOrdering.Matching);
        await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(expectedTotal, CollectionOrdering.Matching);
    }

    [Test]
    public async Task ServerVersion_Should_Set_The_Server_Version()
    {
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start("server");

        new RunTags(activity).ServerVersion(FakeOpenCode.DefaultServerVersion);

        KeyValuePair<string, object?>[] expected = [new("opencode.server.version", FakeOpenCode.DefaultServerVersion)];
        await Assert.That(activity.TagObjects.ToArray()).IsEquivalentTo(expected, CollectionOrdering.Matching);
    }

    [Test]
    public async Task RunTags_Should_Do_Nothing_When_There_Is_No_Activity()
    {
        using var telemetry = new TelemetryCapture();
        using var activity = telemetry.Start("unrelated");
        var tags = new RunTags(null);

        await Assert.That(() =>
        {
            tags.Session(FakeOpenCode.SessionId);
            tags.Step(new ModelRef { Id = "unobserved_model", ProviderId = "unobserved_provider" });
            tags.Cost(1);
            tags.ServerVersion(FakeOpenCode.DefaultServerVersion);
        }).ThrowsNothing();
        await Assert.That(activity.TagObjects.ToArray()).IsEmpty();
    }
}
