using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI;

#pragma warning disable IDE0130 // The extension methods show up wherever the client is used.
namespace OpenCode.Sdk;
#pragma warning restore IDE0130

/// <summary>Provides extension methods for <see cref="OpenCodeClient"/> to create OpenCode agents.</summary>
public static class OpenCodeClientExtensions
{
    /// <summary>Creates an <see cref="AIAgent"/> for an OpenCode client.</summary>
    /// <param name="client">The <see cref="OpenCodeClient"/> to use for the agent.</param>
    /// <param name="options">The session configuration, tools, instructions and callbacks of the agent.</param>
    /// <param name="ownsClient">Whether the agent owns the client and should dispose it. Default is false.</param>
    /// <param name="id">The unique identifier for the agent.</param>
    /// <param name="name">The name of the agent.</param>
    /// <param name="description">The description of the agent.</param>
    /// <param name="loggerFactory">Optional logger factory used to create the agent's logger.</param>
    /// <returns>An <see cref="AIAgent"/> instance backed by the OpenCode client.</returns>
    public static AIAgent AsAIAgent(this OpenCodeClient client, OpenCodeAgentOptions options, bool ownsClient = false,
        string? id = null, string? name = null, string? description = null, ILoggerFactory? loggerFactory = null) =>
        new OpenCodeAgent(client, options, ownsClient, id, name, description, loggerFactory);

    /// <summary>Creates an <see cref="AIAgent"/> for an OpenCode client.</summary>
    /// <param name="client">The <see cref="OpenCodeClient"/> to use for the agent.</param>
    /// <param name="ownsClient">Whether the agent owns the client and should dispose it. Default is false.</param>
    /// <param name="id">The unique identifier for the agent.</param>
    /// <param name="name">The name of the agent.</param>
    /// <param name="description">The description of the agent.</param>
    /// <param name="tools">The application's own functions that the agent can call.</param>
    /// <param name="instructions">Optional instructions to add to the system prompt.</param>
    /// <param name="loggerFactory">Optional logger factory used to create the agent's logger.</param>
    /// <returns>An <see cref="AIAgent"/> instance backed by the OpenCode client.</returns>
    public static AIAgent AsAIAgent(this OpenCodeClient client, bool ownsClient = false,
        string? id = null, string? name = null, string? description = null,
        IList<AIFunction>? tools = null, string? instructions = null, ILoggerFactory? loggerFactory = null) =>
        new OpenCodeAgent(client, ownsClient, id, name, description, tools, instructions, loggerFactory);
}
