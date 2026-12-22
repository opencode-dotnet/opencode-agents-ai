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
    /// <summary>How long OpenCode may take to offer the functions, and to delete a helper session.</summary>
    private const int LimitSeconds = 10;
    private static readonly TimeSpan PreviousRunLimit = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(50);

    private readonly OpenCodeClient _client;
    private readonly AgentTools _tools;
    private readonly string _sessionId;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _lifetime;
    private IAsyncDisposable? _connection;
    private string[] _names = [];

    private ToolConnection(OpenCodeClient client, AgentTools tools, string sessionId, ILogger logger, CancellationToken cancellationToken)
    {
        (_client, _tools, _sessionId, _logger) = (client, tools, sessionId, logger);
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
        try
        {
            // A function that still runs works for nobody any more.
            await _lifetime.CancelOnWorkerAsync().ConfigureAwait(false);
        }
        catch (AggregateException error)
        {
            // Thrown by what a function registered for its cancellation. The caller gets the result of the run, not this.
            _logger.FunctionCancellationFailed(error);
        }
        finally
        {
            if (_connection is not null) { await _connection.DisposeAsync().ConfigureAwait(false); }
            _lifetime.Dispose();
        }
    }

    private async Task ConnectAsync(Func<ClientMcpOptions, IAsyncDisposable> connect, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(LimitSeconds));
        try
        {
            await ConnectWithinLimitAsync(connect, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!cancellationToken.IsCancellationRequested)
        {
            throw new InvalidOperationException($"OpenCode did not offer the agent's functions to the model within {LimitSeconds} seconds. A rule of the OpenCode agent that denies one of them hides it, and an agent that OpenCode does not know has none: {string.Join(", ", _names)}.", error);
        }
    }

    private async Task ConnectWithinLimitAsync(Func<ClientMcpOptions, IAsyncDisposable> connect, CancellationToken token)
    {
        var session = _client.Sessions.GetSessionClient(_sessionId);
        var info = (await session.GetAsync(cancellationToken: token).ConfigureAwait(false)).Session;
        var existing = info.Permissions ?? [];
        var rules = _tools.CompleteRules(_sessionId, existing, _logger);
        if (rules.Count != existing.Count)
        {
            await session.UpdateAsync(new SessionUpdateRequest { Permissions = rules }, cancellationToken: token).ConfigureAwait(false);
        }

        // OpenCode does not offer a function that the session's rules deny, so the run neither serves it nor waits for it.
        var open = _tools.Functions.Where(item => !AgentTools.IsDenied(rules, AgentTools.OfferedName(_sessionId, item.Key))).ToArray();
        if (open.Length == 0) { return; }
        _names = [.. open.Select(item => AgentTools.OfferedName(_sessionId, item.Key))];

        // Code Mode names the functions in a text that a continued session does not renew before its next step, so another session has to tell.
        var helper = AgentTools.UsesCodeMode(rules) ? $"ses_{Guid.NewGuid():N}" : null;
        try
        {
            if (helper is not null) { await CreateHelperAsync(helper, info.Location, token).ConfigureAwait(false); }
            await ConnectAndWaitAsync(open, helper ?? _sessionId, info.Location, connect, token).ConfigureAwait(false);
        }
        finally
        {
            // Also when its creation failed: the server can have created it although the answer was lost.
            if (helper is not null) { await DeleteAsync(helper).ConfigureAwait(false); }
        }
    }

    /// <summary>
    /// The one place that waits for the functions: the server offers them some time after the connection opened and
    /// tells nobody when, but the prompt of a session lists them.
    /// </summary>
    private async Task ConnectAndWaitAsync(KeyValuePair<string, AIFunction>[] functions, string probe, LocationPublicRef location,
        Func<ClientMcpOptions, IAsyncDisposable> connect, CancellationToken token)
    {
        // The server can still list the functions of the session's previous run, whose connection has just closed.
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < PreviousRunLimit && await OffersAsync(probe, token).ConfigureAwait(false);)
        {
            await Task.Delay(Interval, token).ConfigureAwait(false);
        }

        _connection = connect(new ClientMcpOptions
        {
            Name = AgentTools.ConnectionName(_sessionId),
            Location = new LocationSelector { Directory = location.Directory },
            Tools = [.. functions.Select(item => new ClientMcpTool
            {
                Name = item.Key,
                Description = item.Value.Description,
                InputSchema = item.Value.JsonSchema,
                Handler = (arguments, context) => InvokeAsync(item.Key, item.Value, arguments, context),
            })],
        });
        while (!await OffersAsync(probe, token).ConfigureAwait(false)) { await Task.Delay(Interval, token).ConfigureAwait(false); }
    }

    private async Task CreateHelperAsync(string helper, LocationPublicRef location, CancellationToken token)
    {
        await _client.Sessions.CreateSessionAsync(new SessionCreateRequest
        {
            Id = helper,
            Title = "Waiting for an agent's functions",
            Location = location,
            Permissions = new[] { Rule("*", PermissionEffect.Deny), Rule(AgentTools.ConnectionName(_sessionId) + "_*", PermissionEffect.Allow) },
        }, cancellationToken: token).ConfigureAwait(false);

        static PermissionRule Rule(string action, PermissionEffect effect) => new() { Action = action, Resource = "*", Effect = effect };
    }

    /// <summary>Whether the session's next model step has all functions. A server that has not used the directory yet answers with none.</summary>
    private async Task<bool> OffersAsync(string sessionId, CancellationToken token)
    {
        var usage = await _client.Experimental.GetSessionContextUsageAsync(sessionId, new ExperimentalSessionContextUsageRequest { TopItems = 1 },
            cancellationToken: token).ConfigureAwait(false);
        var offered = usage.SessionContextUsage.Prompt.Tools.Select(tool => tool.Label).ToHashSet(StringComparer.Ordinal);
        return Array.TrueForAll(_names, offered.Contains);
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

    private async Task<ClientMcpToolResult> InvokeAsync(string name, AIFunction function, JsonElement arguments, ClientMcpToolContext context)
    {
        try
        {
            // Every session in the directory can call the functions while the run lasts.
            if (context.SessionId is not { } caller
                || !await new SessionOwnership(_client.Sessions, _sessionId).OwnsAsync(caller, _lifetime.Token).ConfigureAwait(false))
            {
                return Failed("This tool belongs to another session.");
            }

            // A subagent takes over the session's rules when it starts, so one from an earlier run may not have the rule that asks.
            if (caller != _sessionId && AgentTools.RequiresApproval(function))
            {
                var info = await _client.Sessions.GetSessionClient(caller).GetAsync(cancellationToken: _lifetime.Token).ConfigureAwait(false);
                if (!AgentTools.IsDecided(_sessionId, name, info.Session.Permissions ?? []))
                {
                    return Failed("This tool needs an approval that this subagent cannot ask for. Start a new subagent for it.");
                }
            }

            _lifetime.Token.ThrowIfCancellationRequested();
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
}
#pragma warning restore OPENCODE001
