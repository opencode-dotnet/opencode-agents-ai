using System.Net;
using System.Text;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>The connection of an application that loses a response, cannot reach an endpoint, or is gone.</summary>
internal sealed class FaultyConnection : DelegatingHandler
{
    private readonly CancellationTokenSource _gone = new();
    private readonly SemaphoreSlim _left = new(0);
    private string? _lose;
    private volatile bool _listens;

    /// <summary>The end of the path of a request that never arrives.</summary>
    public string? Blocked { get; set; }

    /// <summary>The application is gone right after this call of the bridge was answered for the first time.</summary>
    public string? GoneAfter { get; set; }

    public int Lost { get; private set; }

    /// <summary>Whether a call is open in which the bridge can deliver the next hook.</summary>
    public bool Listens => _listens;

    public static OpenCodeClient Connect(HttpMessageHandler handler, OpenCodeServer server) =>
        new(new OpenCodeClientOptions { Endpoint = server.Endpoint, Password = server.Password, HttpHandler = handler });

    /// <summary>Whether the application is gone. Only a run that failed before that reaches the guard.</summary>
    public Task<bool> WaitUntilGoneAsync() => _left.WaitAsync(OpenCodeFixture.HangGuard, CancellationToken.None);

    /// <summary>The next response of a bridge call gets lost: of <c>next</c> the first one that brings a hook.</summary>
    public void LoseResponseOf(string method) => _lose = method;

    /// <summary>For the server this is a crash: every open connection ends, and no new one comes.</summary>
    public async Task LeaveAsync()
    {
        await Task.Run(_gone.Cancel, CancellationToken.None);
        _left.Release();
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri?.AbsolutePath ?? "";
        if (_gone.IsCancellationRequested || (Blocked is { } blocked && path.EndsWith(blocked, StringComparison.Ordinal))) { throw new HttpRequestException("The server cannot be reached."); }
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _gone.Token);
        try
        {
            var listens = path.EndsWith("/next", StringComparison.Ordinal);
            if (listens) { _listens = true; }
            var response = await base.SendAsync(request, both.Token);
            if (listens) { _listens = false; }
            if (_lose is { } method && path.EndsWith("/" + method, StringComparison.Ordinal))
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                if (method != "next" || text.Contains("\"hook\"", StringComparison.Ordinal))
                {
                    _lose = null;
                    Lost++;
                    response.Dispose();
                    throw new HttpRequestException("The response got lost.");
                }

                response.Content = new StringContent(text, Encoding.UTF8, "application/json");
            }

            if (GoneAfter is { } last && response.StatusCode == HttpStatusCode.OK && path.EndsWith("/" + last, StringComparison.Ordinal)) { await LeaveAsync(); }
            return response;
        }
        catch (OperationCanceledException error) when (_gone.IsCancellationRequested)
        {
            throw new HttpRequestException("The application is gone.", error);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _gone.Dispose();
            _left.Dispose();
        }

        base.Dispose(disposing);
    }
}
