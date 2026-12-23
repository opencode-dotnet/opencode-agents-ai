using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>A prompt that a session is about to take. OpenCode stores what the hook leaves here, and the model reads it.</summary>
public sealed class SessionPromptHook
{
    /// <summary>Gets the session: the run's, or one of its subagents, whose prompt the model writes.</summary>
    public required string SessionId { get; init; }

    /// <summary>Gets the ID that the prompt has as a message of the session.</summary>
    public required string MessageId { get; init; }

    /// <summary>Gets or sets the text.</summary>
    public required string Text { get; set; }

    /// <summary>Gets or sets the attached files. One with a <c>data:</c> URI has its bytes in it.</summary>
    public IReadOnlyList<PromptInputFileAttachment>? Files { get; set; }

    /// <summary>Gets or sets the agents that the text mentions.</summary>
    public IReadOnlyList<PromptAgentAttachment>? Agents { get; set; }

    /// <summary>Gets or sets the skills that the model gets with the prompt.</summary>
    public IReadOnlyList<PromptInputSkillAttachment>? Skills { get; set; }

    /// <summary>Gets or sets the data that OpenCode stores with the prompt. The model does not read it.</summary>
    public IReadOnlyDictionary<string, JsonElement>? Metadata { get; set; }

    /// <summary>Gets or sets whether a session that works takes the prompt into its turn, or after it.</summary>
    public required SessionInboxDelivery Delivery { get; set; }
}
