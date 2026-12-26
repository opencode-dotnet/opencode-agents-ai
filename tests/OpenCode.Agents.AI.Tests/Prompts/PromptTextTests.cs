using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Prompts;

namespace OpenCode.Agents.AI.Tests.Prompts;

public sealed class PromptTextTests
{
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
    public async Task Of_Should_Say_Where_It_Cut_A_Result(string end, int length, string expected)
    {
        ChatMessage message = new(ChatRole.Tool, [new FunctionResultContent("1", new string('a', length) + end)]) { AuthorName = "Fixer" };

        await Assert.That(PromptText.Of([message], "Reviewer").Single()).IsEqualTo($"[Result of 1] {new string('a', Math.Min(length, 500))}{expected}");
    }
}
