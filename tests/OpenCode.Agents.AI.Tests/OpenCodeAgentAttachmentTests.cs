using Microsoft.Extensions.AI;
using NSubstitute;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests;

public sealed class OpenCodeAgentAttachmentTests
{
    /// <summary>How OpenCode names a file of an earlier message: by the hash of its bytes.</summary>
    private const string StoredFile = "media:9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";

    private readonly FakeOpenCode _fake = new();

    [Test]
    [Arguments("Read these.")]
    [Arguments("")]
    public async Task RunAsync_Should_Send_Attachments_With_The_Prompt(string text)
    {
        var sent = await SendAsync(
            new ChatMessage(ChatRole.User, [new TextContent(text), new DataContent("data:text/plain;base64,aGk=") { Name = "note.txt" }]),
            new ChatMessage(ChatRole.User, [new UriContent("file:///srv/report.pdf?start=2&end=4", "application/pdf"), new UriContent("data:image/png;base64,aGk=", "image/png"), new UriContent(StoredFile, "image/png")]));

        await Assert.That(sent.Text.Trim()).IsEqualTo(text);
        await Assert.That(sent.Files!).IsEquivalentTo(
        [
            new PromptInputFileAttachment { Uri = "data:text/plain;base64,aGk=", Name = "note.txt" },
            new PromptInputFileAttachment { Uri = "file:///srv/report.pdf?start=2&end=4" },
            new PromptInputFileAttachment { Uri = "data:image/png;base64,aGk=" },
            new PromptInputFileAttachment { Uri = StoredFile },
        ], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RunAsync_Should_Refuse_An_Attachment_It_Cannot_Send(bool hosted)
    {
        await using var agent = new OpenCodeAgent(_fake.Client);
        AIContent content = hosted ? new HostedFileContent("file_1") : new UriContent("https://example.com/a.png", "image/png");

        var error = await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await agent.RunAsync([new ChatMessage(ChatRole.User, [new TextContent("Look."), content])]));

        await Assert.That(error?.Message).Contains(content.GetType().Name);
        await Assert.That(_fake.Sessions.ReceivedCalls()).IsEmpty();
    }

    [Test]
    public async Task RunAsync_Should_Accept_A_Message_That_Records_Another_Agents_Work()
    {
        var sent = await SendAsync(new ChatMessage(ChatRole.Assistant,
        [
            new TextReasoningContent("thinking"), new FunctionCallContent("c1", "read"), new FunctionResultContent("c1", "text"),
            new TextContent("The answer."), new UsageContent(new UsageDetails()),
        ]));

        await Assert.That(sent.Text).IsEqualTo("The answer.");
        await Assert.That(sent.Files).IsNull();
    }

    private async Task<SessionPromptRequest> SendAsync(params ChatMessage[] messages)
    {
        SessionPromptRequest? sent = null;
        _fake.OnPrompt(request =>
        {
            sent = request;
            return [TurnEvents.Delivered(request.Id.Value!), TurnEvents.Text("done"), TurnEvents.Succeeded()];
        });
        await using var agent = new OpenCodeAgent(_fake.Client);

        var response = await agent.RunAsync(messages);

        await Assert.That(response.Text).IsEqualTo("done");
        return sent!; // The run answered, so it sent a prompt.
    }
}
