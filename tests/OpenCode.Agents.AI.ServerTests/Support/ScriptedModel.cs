using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>A model provider on this machine that plays a <see cref="Script"/>, so the tests need no key and no network.</summary>
internal sealed class ScriptedModel : IAsyncDisposable
{
    private readonly HttpListener _listener = new();
    private readonly SemaphoreSlim _ended = new(0);

    public ScriptedModel()
    {
        using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Address = new UriBuilder("http", "127.0.0.1", ((IPEndPoint)probe.LocalEndPoint!).Port).Uri; // A bound socket has an address.
        }

        _listener.Prefixes.Add(Address.AbsoluteUri);
        _listener.Start();
        _ = Task.Run(ListenAsync);
    }

    public Uri Address { get; }

    /// <summary>An endpoint that only looks at the requests, whatever their protocol is.</summary>
    public bool Refuses { get; set; }

    /// <summary>OpenCode gives up after a bad request, and tries again when the service is not available.</summary>
    public HttpStatusCode Refusal { get; init; } = HttpStatusCode.BadRequest;

    /// <summary>How many requests wait for an answer that does not come.</summary>
    public int Silent { get; private set; }

    /// <summary>All that the model got to read.</summary>
    public ConcurrentQueue<string> Requests { get; } = new();

    /// <summary>The headers of each request, in the same order.</summary>
    public ConcurrentQueue<NameValueCollection> Headers { get; } = new();

    public async ValueTask DisposeAsync()
    {
        _listener.Close();
        await _ended.WaitAsync();
        _ended.Dispose();
    }

    private async Task ListenAsync()
    {
        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await _listener.GetContextAsync();
            }
            catch (Exception error) when (error is HttpListenerException or ObjectDisposedException)
            {
                _ended.Release();
                return;
            }

            try
            {
                await AnswerAsync(context);
            }
            catch (Exception error) when (error is HttpListenerException or IOException or ObjectDisposedException)
            {
                // OpenCode does not wait for the answer of a turn that was cancelled.
                context.Response.Abort();
            }
        }
    }

    private async Task AnswerAsync(HttpListenerContext context)
    {
        if (context.Request.HttpMethod == "GET")
        {
            context.Response.Close();
            return;
        }

        using var reader = new StreamReader(context.Request.InputStream);
        var request = await reader.ReadToEndAsync();
        Requests.Enqueue(request);
        Headers.Enqueue(context.Request.Headers);
        if (Refuses)
        {
            context.Response.StatusCode = (int)Refusal;
            context.Response.Close();
            return;
        }

        var sent = JsonNode.Parse(request)!; // OpenCode sends an object with the messages.
        var calls = NextCalls(sent["messages"]!.AsArray(), [.. (sent["tools"]?.AsArray() ?? []).Select(tool => (string?)tool?["function"]?["name"] ?? "")]);
        if (calls is [{ } silence, ..] && (string?)silence["function"]?["name"] == Script.Silence.Tool)
        {
            Silent++;
            return;
        }

        if (calls is [{ } call, ..] && (string?)call["function"]?["name"] == Script.Failure.Tool)
        {
            context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
            context.Response.Close();
            return;
        }

        var delta = calls.Count == 0
            ? new JsonObject { ["role"] = "assistant", ["content"] = "done" }
            : new JsonObject { ["role"] = "assistant", ["tool_calls"] = calls };
        var body = $"data: {Chunk(delta, null)}\n\ndata: {Chunk([], calls.Count == 0 ? "stop" : "tool_calls")}\n\ndata: [DONE]\n\n";
        context.Response.ContentType = "text/event-stream";
        var bytes = Encoding.UTF8.GetBytes(body);
        await context.Response.OutputStream.WriteAsync(bytes);
        context.Response.Close();
    }

    /// <summary>The calls of the turn that is due in the last script. The answers after its prompt say how many turns it had. An application's function has a prefix.</summary>
    private static JsonArray NextCalls(JsonArray messages, IReadOnlyList<string> tools)
    {
        var texts = messages.Select(message => (string?)message!["role"] == "user" ? Text(message["content"]) : "").ToList(); // The list has no null.
        var start = texts.FindLastIndex(text => text.Contains(Script.Mark, StringComparison.Ordinal));
        if (start < 0) { return []; }
        // Another agent's words come after the task, each on a line of its own.
        var line = texts[start].Split('\n').Last(text => text.Contains(Script.Mark, StringComparison.Ordinal));
        var script = line[(line.IndexOf(Script.Mark, StringComparison.Ordinal) + Script.Mark.Length)..];
        var turns = JsonSerializer.Deserialize<Turn[][]>(script)!; // Script wrote it.
        var turn = messages.Skip(start).Count(message => (string?)message!["role"] == "assistant");
        return turn >= turns.Length ? [] : [.. turns[turn].Select((step, index) => new JsonObject
        {
            ["index"] = index,
            ["id"] = Guid.NewGuid().ToString("N"),
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = tools.FirstOrDefault(tool => tool.EndsWith("_" + step.Tool, StringComparison.Ordinal)) ?? step.Tool, ["arguments"] = step.Input.GetRawText() },
        })];
    }

    private static string Text(JsonNode? content) => content switch
    {
        JsonArray parts => string.Concat(parts.Select(part => (string?)part?["text"])),
        JsonValue text => text.ToString(),
        _ => "",
    };

    private static string Chunk(JsonObject delta, string? finish) => new JsonObject
    {
        ["id"] = "x",
        ["object"] = "chat.completion.chunk",
        ["created"] = 1,
        ["model"] = "m",
        ["choices"] = new JsonArray(new JsonObject { ["index"] = 0, ["delta"] = delta, ["finish_reason"] = finish }),
    }.ToJsonString();

    private sealed record Turn(string Tool, JsonElement Input);
}
