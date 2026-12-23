using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>Where a file of a prompt comes from: <c>inline</c>, or <c>uri</c> with its address.</summary>
internal sealed record BridgePromptFileSource(string Type, string? Uri = null)
{
    public IPromptFileSource ToSdk() => Uri is null ? new PromptFileSourceInline() : new PromptFileSourceUri { Uri = Uri };
}
