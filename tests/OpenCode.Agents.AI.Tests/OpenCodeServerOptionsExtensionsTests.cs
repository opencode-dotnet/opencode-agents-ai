using System.Text.Json.Nodes;
using OpenCode.Sdk;
using Testably.Abstractions;

namespace OpenCode.Agents.AI.Tests;

public sealed class OpenCodeServerOptionsExtensionsTests
{
    private static readonly RealFileSystem FileSystem = new();
    private static readonly string Folder = FileSystem.Path.Combine(AppContext.BaseDirectory, "opencode-plugin");

    [Test]
    [Arguments(null, "{}")]
    [Arguments("""{"model":"p/m","plugins":["./own"]}""", """{"model":"p/m","plugins":["./own"]}""")]
    public async Task AddAgentBridge_Should_Add_The_Plugin_And_Keep_What_Is_There(string? given, string kept)
    {
        var options = new OpenCodeServerOptions { Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["OTHER"] = "x" } };
        if (given is not null) { options.Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["OTHER"] = "x", ["OPENCODE_CONFIG_CONTENT"] = given }; }

        var same = options.AddAgentBridge();

        var expected = JsonNode.Parse(kept)!.AsObject(); // A JSON object.
        if (expected["plugins"] is not JsonArray plugins) { expected["plugins"] = plugins = []; }
        plugins.Add((JsonNode)Folder);
        await Assert.That(same).IsSameReferenceAs(options);
        await Assert.That(options.Environment["OTHER"]).IsEqualTo("x");
        await Assert.That(JsonNode.DeepEquals(JsonNode.Parse(options.Environment["OPENCODE_CONFIG_CONTENT"]), expected)).IsTrue();
        await Assert.That(FileSystem.File.Exists(FileSystem.Path.Combine(Folder, "index.ts"))).IsTrue();
    }

    [Test]
    [Arguments("[]", "OPENCODE_CONFIG_CONTENT is not a JSON object.")]
    [Arguments("""{"plugins":"./my-plugin"}""", "'plugins' in OPENCODE_CONFIG_CONTENT is not a JSON array.")]
    public async Task AddAgentBridge_Should_Refuse_A_Configuration_That_It_Cannot_Extend(string content, string expected)
    {
        var options = new OpenCodeServerOptions { Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["OPENCODE_CONFIG_CONTENT"] = content } };

        await Assert.That(options.AddAgentBridge).Throws<InvalidOperationException>().WithMessage(expected, StringComparison.Ordinal);
    }
}
