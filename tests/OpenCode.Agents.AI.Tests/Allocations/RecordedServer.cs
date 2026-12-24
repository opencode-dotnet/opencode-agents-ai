using System.Globalization;
using System.Net;
using System.Text;

namespace OpenCode.Agents.AI.Tests.Allocations;

/// <summary>
/// Answers as OpenCode 2.6.7 did in one recorded turn: each line has a request with its status, or <c>event</c>, and the answer. After the prompt's
/// delivery each event comes when the caller has the update of the one before, so the agent waits for it, as with a real model. The prompt's ID is new in each run and is written over the recorded one, which has the same length.
/// </summary>
internal sealed class RecordedServer : HttpMessageHandler, IAsyncDisposable
{
    private const string Id = "msg_";
    private const int IdLength = 36;
    private readonly Dictionary<string, (HttpStatusCode Status, byte[] Body)> _answers = [with(StringComparer.Ordinal)];
    private readonly List<byte[]> _events = [];
    private readonly List<(byte[] Bytes, int At)> _promptIds = [];
    private readonly SemaphoreSlim _prompted = new(0);
    private readonly SemaphoreSlim _taken = new(0);
    private readonly SemaphoreSlim _never = new(0);
    private readonly int _delivered;

    /// <param name="turn">The lines of the recorded turn, whose answer is the text "done".</param>
    /// <param name="answer">In how many pieces another answer comes, and each piece. Without pieces the recorded one stays.</param>
    public RecordedServer(string turn, (int Pieces, string Piece) answer)
    {
        var promptId = turn.Substring(turn.IndexOf(Id, turn.IndexOf("/prompt 200\t", StringComparison.Ordinal), StringComparison.Ordinal), IdLength);
        foreach (var line in turn.Split(['\n'], StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t')))
        {
            var count = answer.Pieces > 0 && line[1].Contains("\"delta\":\"", StringComparison.Ordinal) ? answer.Pieces : 1;
            var text = count > 1 ? answer.Piece : string.Concat(Enumerable.Repeat(answer.Piece, answer.Pieces));
            var body = answer.Pieces > 0 ? string.Join($"\"{text}\"", line[1].Split(["\"done\""], StringSplitOptions.None)) : line[1];
            var isEvent = line[0] == "event";
            var bytes = Encoding.UTF8.GetBytes(isEvent ? $"data: {body}\n\n" : body);
            for (var at = Find(bytes, promptId, 0); at >= 0; at = Find(bytes, promptId, at + 1)) { _promptIds.Add((bytes, at)); }
            if (body.Contains("\"session.inbox.delivered\"", StringComparison.Ordinal)) { _delivered = _events.Count; }
            if (isEvent) { _events.AddRange(Enumerable.Repeat(bytes, count)); }
            else { _answers[line[0][..^4]] = ((HttpStatusCode)int.Parse(line[0][^3..], CultureInfo.InvariantCulture), bytes); }
        }
    }

    /// <summary>The caller has an update, so the next event can come.</summary>
    public void Take() => _taken.Release();

    /// <summary>The server is also the connection of the application's functions. The recorded model has called its function already.</summary>
    public ValueTask DisposeAsync() => default;

    protected override void Dispose(bool disposing)
    {
        _prompted.Dispose();
        _taken.Dispose();
        _never.Dispose();
        base.Dispose(disposing);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath; // The SDK's requests have one.
        if (path == "/api/event") { return new HttpResponseMessage { Content = new StreamContent(new Events(this)) { Headers = { ContentType = new("text/event-stream") } } }; }
        if (path.EndsWith("/prompt", StringComparison.Ordinal))
        {
            var sent = await request.Content!.ReadAsByteArrayAsync(cancellationToken); // A prompt has a content.
            foreach (var (bytes, at) in _promptIds) { Buffer.BlockCopy(sent, Find(sent, Id, 0), bytes, at, IdLength); }
            for (var left = _taken.CurrentCount; left > 0; left--) { await _taken.WaitAsync(cancellationToken); } // The turn before left some.
            _prompted.Release();
        }

        var (status, body) = _answers[$"{request.Method} {path}"];
        return new HttpResponseMessage(status) { Content = new ByteArrayContent(body) { Headers = { ContentType = new("application/json") } } };
    }

    private static int Find(byte[] bytes, string text, int start)
    {
        var at = bytes.AsSpan(start).IndexOf(Encoding.UTF8.GetBytes(text));
        return at < 0 ? at : at + start;
    }

    private sealed class Events(RecordedServer server) : MemoryStream
    {
        private int _next;
        private ReadOnlyMemory<byte> _rest;

#if NET472
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadNextAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();
#else
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ReadNextAsync(buffer, cancellationToken);
#endif

        private async ValueTask<int> ReadNextAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (_rest.IsEmpty)
            {
                if (_next == 1) { await server._prompted.WaitAsync(cancellationToken); }
                else if (_next == server._events.Count) { await server._never.WaitAsync(cancellationToken); }
                else if (_next > server._delivered) { await server._taken.WaitAsync(cancellationToken); }
                _rest = server._events[_next++];
            }

            var count = Math.Min(_rest.Length, buffer.Length);
            _rest[..count].CopyTo(buffer);
            _rest = _rest[count..];
            return count;
        }
    }
}
