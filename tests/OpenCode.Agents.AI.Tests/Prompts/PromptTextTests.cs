using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Prompts;

namespace OpenCode.Agents.AI.Tests.Prompts;

public sealed class PromptTextTests
{
    internal sealed record Stock(int Crates);

    /// <summary>What has no other author stays as it was before the authors counted, an empty message included.</summary>
    [Test]
    public async Task Of_Should_Say_Who_Said_And_Did_What()
    {
        ChatMessage[] messages =
        [
            new(ChatRole.User, "The price is wrong."),
            new(ChatRole.Assistant, [new TextContent("I look."), new FunctionCallContent("1", "edit", new Dictionary<string, object?>(StringComparer.Ordinal) { ["path"] = "Cart.cs", ["count"] = 2 })]) { AuthorName = "Fixer" },
            new(ChatRole.Tool, [new FunctionResultContent("1", "Edited")]) { AuthorName = "Fixer" },
            new(ChatRole.Assistant, [new TextReasoningContent("thinking"), new UsageContent()]) { AuthorName = "Fixer" },
            new(ChatRole.User, "\n\nIt was taken twice.") { AuthorName = "Fixer" },
            new(ChatRole.Assistant, [new TextContent("mine"), new FunctionCallContent("2", "read")]) { AuthorName = "Reviewer" },
            new(ChatRole.Tool, [new FunctionResultContent("2", "known already")]) { AuthorName = "Reviewer" },
            new(ChatRole.Tool, [new FunctionResultContent("call_3", "Transferred.")]) { AuthorName = "Reviewer" },
        ];

        await Assert.That(string.Join('\n', PromptText.Of(messages, "Reviewer"))).IsEqualTo("""
            The price is wrong.
            [Fixer] I look.
            [Fixer used edit] path: Cart.cs, count: 2
            [Result of edit] Edited
            [Fixer] It was taken twice.
            mine

            [Result of call_3] Transferred.
            """.ReplaceLineEndings("\n"));
    }

    /// <summary>A character of two parts must not lose one of them.</summary>
    [Test]
    [Arguments("", 500, "")]
    [Arguments("", 501, "… [cut here, 1 more characters]")]
    [Arguments("😀", 499, "… [cut here, 2 more characters]")]
    public async Task Of_Should_Say_Where_It_Cut_The_Result_Of_Another_Agent(string end, int length, string expected)
    {
        ChatMessage[] messages = [new(ChatRole.Assistant, [new FunctionCallContent("1", "read")]) { AuthorName = "Fixer" }, new(ChatRole.Tool, [new FunctionResultContent("1", new string('a', length) + end)]) { AuthorName = "Fixer" }];

        await Assert.That(PromptText.Of(messages, "Reviewer").Last()).IsEqualTo($"[Result of read] {new string('a', Math.Min(length, 500))}{expected}");
    }

    /// <summary>An earlier run has left the call to the caller, so its result is nowhere else, whoever brings it.</summary>
    [Test]
    [Arguments(null)]
    [Arguments("Deniz")]
    public async Task Of_Should_Keep_The_Whole_Result_Of_The_Caller(string? author)
    {
        var result = new string('a', 2000);

        await Assert.That(PromptText.Of([new(ChatRole.Tool, [new FunctionResultContent("1", result)]) { AuthorName = author }], "Reviewer").Single()).IsEqualTo("[Result of 1] " + result);
    }

    [Test]
    public async Task Of_Should_Write_A_Result_As_A_Function_Of_The_Application_Does()
    {
        object?[] results = [new Stock(7), JsonElement.Parse("\"text\""), new TextContent("content"), null];

        var lines = PromptText.Of([new(ChatRole.Tool, [.. results.Select(result => new FunctionResultContent("1", result))])], "Reviewer");

        await Assert.That(lines.Select(line => string.Concat(line.Where(c => !char.IsWhiteSpace(c))))).IsEquivalentTo(["[Resultof1]{\"crates\":7}", "[Resultof1]text", "[Resultof1]content", "[Resultof1]"]);
    }
}
