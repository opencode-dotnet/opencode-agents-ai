using System.Text.Json;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

/// <summary>When an event happened, in milliseconds, and its assistant message; the SDK's event interface has neither.</summary>
internal readonly record struct EventOrigin(double? Created, string? MessageId = null)
{
    public static EventOrigin Of(IEvent current) => current switch
    {
        SessionStepStarted item => new(item.Created, item.Data.AssistantMessageId),
        SessionStepEnded item => new(item.Created, item.Data.AssistantMessageId),
        SessionTextStarted item => new(item.Created, item.Data.AssistantMessageId),
        SessionTextDelta item => new(item.Created, item.Data.AssistantMessageId),
        SessionTextEnded item => new(item.Created, item.Data.AssistantMessageId),
        SessionReasoningStarted item => new(item.Created, item.Data.AssistantMessageId),
        SessionReasoningDelta item => new(item.Created, item.Data.AssistantMessageId),
        SessionReasoningEnded item => new(item.Created, item.Data.AssistantMessageId),
        SessionToolInputStarted item => new(item.Created, item.Data.AssistantMessageId),
        SessionToolCalled item => new(item.Created, item.Data.AssistantMessageId),
        SessionToolSuccess item => new(item.Created, item.Data.AssistantMessageId),
        SessionToolFailed item => new(item.Created, item.Data.AssistantMessageId),
        SessionExecutionSucceeded item => new(item.Created),
        SessionExecutionFailed item => new(item.Created),
        SessionExecutionInterrupted item => new(item.Created),
        UnknownEvent item when item.Payload.TryGetProperty("created", out var created) && created.ValueKind == JsonValueKind.Number =>
            new(created.GetDouble()),
        _ => default,
    };
}
