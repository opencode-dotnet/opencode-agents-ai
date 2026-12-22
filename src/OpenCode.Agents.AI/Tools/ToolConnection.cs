using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tools;

#pragma warning disable OPENCODE001 // The SDK marks its client-hosted tools and its read of a session's prompt as experimental.
/// <summary>Serves the application's functions to OpenCode while one run lasts.</summary>
internal sealed class ToolConnection : IAsyncDisposable
{
    private const string CodeModeTool = "execute";

    /// <summary>How long OpenCode may take to offer the functions, and to delete a helper session.</summary>
    private const int LimitSeconds = 10;
    private static readonly TimeSpan PreviousRunLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    private readonly OpenCodeClient _client;
    private readonly AgentTools _tools;
    private readonly string _sessionId;
    private readonly ILogger _logger;
    private readonly string[] _names;
    private readonly CancellationTokenSource _lifetime;
    private IAsyncDisposable? _connection;

    private ToolConnection(OpenCodeClient client, AgentTools tools, string sessionId, ILogger logger, CancellationToken cancellationToken)
    {
        (_client, _tools, _sessionId, _logger) = (client, tools, sessionId, logger);
        _names = [.. tools.Functions.Keys.Select(name => $"{AgentTools.ConnectionName(sessionId)}_{name}")];
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    }

    /// <summary>Connects the functions and returns when the session's next model step has them.</summary>
    public static async Task<ToolConnection> OpenAsync(OpenCodeClient client, AgentTools tools, string sessionId,
        Func<ClientMcpOptions, IAsyncDisposable> connect, ILogger logger, CancellationToken cancellationToken)
    {
        var connection = new ToolConnection(client, tools, sessionId, logger, cancellationToken);
        try
        {
            if (tools.Functions.Count != 0) { await connection.ConnectAsync(connect, cancellationToken).ConfigureAwait(false); }
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        // A function that still runs works for nobody any more.
        await _lifetime.CancelOnWorkerAsync().ConfigureAwait(false);
        if (_connection is not null) { await _connection.DisposeAsync().ConfigureAwait(false); }
        _lifetime.Dispose();
    }

    private async Task ConnectAsync(Func<ClientMcpOptions, IAsyncDisposable> connect, CancellationToken cancellationToken)
    {
        var session = _client.Sessions.GetSessionClient(_sessionId);
        var info = (await session.GetAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Session;
        if (_tools.CompleteRules(_sessionId, info.Permissions, _logger) is { } rules)
        {
            await session.UpdateAsync(new SessionUpdateRequest { Permissions = rules.ToList() }, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        // The server can still list the functions of the session's previous run, whose connection has just closed.
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < PreviousRunLimit && await FindAsync(_sessionId, cancellationToken).ConfigureAwait(false) == Offer.Direct;)
        {
            await Task.Delay(Interval, cancellationToken).ConfigureAwait(false);
        }

        _connection = connect(new ClientMcpOptions
        {
            Name = AgentTools.ConnectionName(_sessionId),
            Location = new LocationSelector { Directory = info.Location.Directory },
            Tools = [.. _tools.Functions.Select(item => new ClientMcpTool
            {
                Name = item.Key,
                Description = item.Value.Description,
                InputSchema = item.Value.JsonSchema,
                Handler = (arguments, context) => InvokeAsync(item.Value, arguments, context),
            })],
        });
        await WaitAsync(info.Location, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The one place that waits for the functions: the server offers them some time after the connection opened and
    /// tells nobody when. The session's own prompt shows it, unless the application turned Code Mode on.
    /// </summary>
    private async Task WaitAsync(LocationPublicRef location, CancellationToken cancellationToken)
    {
        if (await PollAsync(_sessionId, cancellationToken).ConfigureAwait(false) != Offer.CodeMode) { return; }

        // Code Mode names the functions in a text that a continued session does not renew before its next step.
        var helper = (await _client.Sessions.CreateSessionAsync(new SessionCreateRequest
        {
            Title = "Waiting for an agent's functions",
            Location = location,
            Permissions = new[] { Rule("*", PermissionEffect.Deny), Rule(AgentTools.ConnectionName(_sessionId) + "_*", PermissionEffect.Allow) },
        }, cancellationToken: CancellationToken.None).ConfigureAwait(false)).Session.Id; // A request that stops halfway could leave the session behind.
        try
        {
            await PollAsync(helper, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await DeleteAsync(helper).ConfigureAwait(false);
        }

        static PermissionRule Rule(string action, PermissionEffect effect) => new() { Action = action, Resource = "*", Effect = effect };
    }

    private async Task<Offer> PollAsync(string sessionId, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var offer = await FindAsync(sessionId, cancellationToken).ConfigureAwait(false);
            if (offer != Offer.Missing) { return offer; }
            if (clock.Elapsed.TotalSeconds >= LimitSeconds)
            {
                throw new InvalidOperationException($"OpenCode did not offer the agent's functions to the model within {LimitSeconds} seconds. A permission rule that denies one of them hides it: {string.Join(", ", _names)}.");
            }

            await Task.Delay(Interval, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Offer> FindAsync(string sessionId, CancellationToken cancellationToken)
    {
        var usage = await _client.Experimental.GetSessionContextUsageAsync(sessionId, new ExperimentalSessionContextUsageRequest { TopItems = 1 },
            cancellationToken: cancellationToken).ConfigureAwait(false);
        var prompt = usage.SessionContextUsage.Prompt;
        // The server could not prepare the prompt, for example because the agent does not exist. The run reports it.
        if (prompt.Source == SessionContextUsagePromptSource.Estimated) { return Offer.Unknown; }

        var offered = prompt.Tools.Select(tool => tool.Label).ToHashSet(StringComparer.Ordinal);
        if (Array.TrueForAll(_names, offered.Contains)) { return Offer.Direct; }
        return offered.Contains(CodeModeTool) ? Offer.CodeMode : Offer.Missing;
    }

    private async Task DeleteAsync(string helper)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(LimitSeconds));
        try
        {
            await _client.Sessions.GetSessionClient(helper).RemoveAsync(cancellationToken: limit.Token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is OpenCodeException or OperationCanceledException)
        {
            _logger.HelperSessionLeft(error, helper);
        }
    }

    private async Task<ClientMcpToolResult> InvokeAsync(AIFunction function, JsonElement arguments, ClientMcpToolContext context)
    {
        try
        {
            // Every session in the directory can call the functions while the run lasts.
            if (context.SessionId is not { } caller
                || !await new SessionOwnership(_client.Sessions, _sessionId).OwnsAsync(caller, _lifetime.Token).ConfigureAwait(false))
            {
                return Failed("This tool belongs to another session.");
            }

            var values = arguments.EnumerateObject().ToDictionary(item => item.Name, item => (object?)item.Value, StringComparer.Ordinal);
            var result = await function.InvokeAsync(new AIFunctionArguments(values, StringComparer.Ordinal), _lifetime.Token).ConfigureAwait(false);
            return FunctionResult.From(result, function.JsonSerializerOptions);
        }
        catch (Exception error)
        {
            // The text of an application's exception can hold what the model must not see. A run that ended cancels its functions.
            if (!_lifetime.IsCancellationRequested) { _logger.FunctionFailed(error, function.Name); }
            return Failed("Error: Function failed.");
        }
    }

    private static ClientMcpToolResult Failed(string message) => new() { Content = [ClientMcpContent.FromText(message)], IsError = true };

    private enum Offer { Missing, Direct, CodeMode, Unknown }
}
#pragma warning restore OPENCODE001
