using System.Threading.Channels;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Turns;

internal sealed class EventPump : IAsyncDisposable
{
    /// <summary>Room for a server to restart at the same address: with the SDK's pauses, 5 to 15 s after a drop.</summary>
    internal const int MaxFailedAttempts = 6;
    internal const string ServerGoneMessage =
        "The event stream disconnected and the server did not come back. The session can continue when the server is back.";

    private readonly Channel<IEvent> _channel = Channel.CreateUnbounded<IEvent>();
    private readonly CancellationToken _caller;
    private readonly CancellationTokenSource _lifetime;
    private readonly Task _read;

    private EventPump(EventsClient events, CancellationToken cancellationToken)
    {
        _caller = cancellationToken;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        // The loops only fill the channel. Without the caller's context, .NET Framework does not copy it at each of their waits.
        using (ExecutionContext.IsFlowSuppressed() ? null : (AsyncFlowControl?)ExecutionContext.SuppressFlow()) { _read = Task.WhenAll(ReadAsync(events), WatchAsync(events)); }
    }

    public static EventPump Start(EventsClient events, CancellationToken cancellationToken) => new(events, cancellationToken);

    public ChannelReader<IEvent> Reader => _channel.Reader;

    /// <summary>Ends the events with an error. After the caller's cancellation it has the caller's own token, so whoever waits for the events needs none.</summary>
    public void Fail(Exception error) =>
        _channel.Writer.TryComplete(_caller.IsCancellationRequested ? new OperationCanceledException(error.Message, error, _caller) : error);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _lifetime.CancelOnWorkerAsync().ConfigureAwait(false);
            await _read.ConfigureAwait(false);
        }
        finally
        {
            _lifetime.Dispose();
        }
    }

    private async Task ReadAsync(EventsClient events)
    {
        try
        {
            await foreach (var @event in events.SubscribeAsync(cancellationToken: _lifetime.Token).ConfigureAwait(false))
            {
                _channel.Writer.TryWrite(@event);
            }

            _channel.Writer.TryComplete();
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }

    private async Task WatchAsync(EventsClient events)
    {
        try
        {
            await foreach (var state in events.WatchConnectionAsync(_lifetime.Token).ConfigureAwait(false))
            {
                if (state.Status == EventConnectionStatus.Reconnecting && state.Attempt >= MaxFailedAttempts)
                {
                    _channel.Writer.TryComplete(new InvalidOperationException(ServerGoneMessage, state.Error));
                    return;
                }
            }
        }
        catch (Exception error)
        {
            Fail(error);
        }
    }
}
