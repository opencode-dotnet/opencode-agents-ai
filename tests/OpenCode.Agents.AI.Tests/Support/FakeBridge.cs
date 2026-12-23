using System.Text.Json;
using System.Threading.Channels;
using NSubstitute;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Support;

/// <summary>Answers the calls to the bridge as <c>opencode-plugin/index.ts</c> does: a hook stays open until its answer has arrived.</summary>
internal sealed class FakeBridge
{
    private readonly Lock _gate = new();
    private readonly List<(string Id, string Name, object Content)> _open = [];
    private readonly Channel<bool> _changed = Channel.CreateUnbounded<bool>();
    private readonly Channel<JsonElement> _answers = Channel.CreateUnbounded<JsonElement>();

    public FakeBridge()
    {
        Rpc.CallAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<RpcCallRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => CallAsync(call.ArgAt<string>(1), call.Arg<RpcCallRequest>(), call.Arg<CancellationToken>()));
        Plugins.ListPluginsAsync(Arg.Any<PluginListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            var response = new PluginListResponse
            {
                Status = 200,
                Plugins = States is null ? [] : [Plugin("opencode.agent", new PluginStateActive()), .. States.Select(state => Plugin("opencode-agents-ai-bridge-1", state))],
                Location = new LocationPublicRef { Directory = "test-directory" },
            };
            Listed?.Invoke();
            return response;
        });
    }

    public RpcClient Rpc { get; } = Substitute.For<RpcClient>();

    public PluginsClient Plugins { get; } = Substitute.For<PluginsClient>();

    /// <summary>What OpenCode's list of plugins says about the bridge. Null while OpenCode still loads the first plugins.</summary>
    public IReadOnlyList<IPluginState>? States { get; set; } = [];

    /// <summary>What happens on the server after it gave its list.</summary>
    public Action? Listed { get; set; }

    /// <summary>The names of the calls, without <c>next</c>.</summary>
    public List<string> Calls { get; } = [];

    public JsonElement? Registered { get; private set; }

    public JsonElement? Unregistered { get; private set; }

    /// <summary>The hooks that the last <c>next</c> named, because their answers had not arrived.</summary>
    public IReadOnlyList<string?> Have { get; private set; } = [];

    /// <summary>The directories in which the bridge is not loaded.</summary>
    public HashSet<string> Without { get; } = [with(StringComparer.Ordinal)];

    /// <summary>What a call does before it returns, for a lost response or an error. It gets the call's name and its input.</summary>
    public Action<string, JsonElement>? Before { get; set; }

    public Action<string, JsonElement>? After { get; set; }

    public bool Lost { get; set; }

    /// <summary>The providers that the directory has already.</summary>
    public IReadOnlyList<string> Taken { get; set; } = [];

    /// <summary>The provider that another run uses with other models.</summary>
    public string? Different { get; set; }

    /// <summary>A wrong bridge: <c>next</c> comes back at once and brings nothing.</summary>
    public bool Hasty { get; set; }

    /// <summary>Counts the calls of <c>next</c>.</summary>
    public SemaphoreSlim Nexts { get; } = new(0);

    public void Ask(string id, string name, object content)
    {
        lock (_gate) { _open.Add((id, name, content)); }
        _changed.Writer.TryWrite(true);
    }

    /// <summary>Only a hang reaches it: without an answer the bridge would wait for ever.</summary>
    public static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(20);

    public Task<JsonElement> AnswerAsync() => _answers.Reader.ReadAsync().AsTask().WaitAsync(HangGuard);

    private async Task<RpcCallResponse> CallAsync(string method, RpcCallRequest request, CancellationToken token)
    {
        var input = request.Input!.Value; // Every call of the bridge has an input.
        if (Without.Contains(request.Location?.Directory ?? "")) { throw Unavailable(); }
        if (method != "next") { lock (_gate) { Calls.Add(method); } }
        Before?.Invoke(method, input);
        object output = new { };
        switch (method)
        {
            case "hello": output = new { taken = Taken, forbidden = Array.Empty<string>() }; break;
            case "register": (Registered, output) = (input, new { different = Different }); break;
            case "next": output = await NextAsync(input, token); break;
            case "answer": Settle(input); break;
            case "unregister": Unregistered = input; break;
        }

        After?.Invoke(method, input);
        return new RpcCallResponse { Status = 200, Call = new RpcOutput { Output = JsonSerializer.SerializeToElement(output) } };
    }

    private async Task<object> NextAsync(JsonElement input, CancellationToken token)
    {
        var have = input.GetProperty("have").EnumerateArray().Select(id => id.GetString()).ToArray();
        Have = have;
        Nexts.Release();
        if (Hasty) { return new { }; }
        while (true)
        {
            if (Lost) { return new { lost = true }; }
            lock (_gate)
            {
                if (_open.FirstOrDefault(hook => !have.Contains(hook.Id)) is { Id: not null } hook) { return new { hook = new { id = hook.Id, name = hook.Name, content = hook.Content } }; }
            }

            await _changed.Reader.ReadAsync(token);
        }
    }

    private void Settle(JsonElement input)
    {
        bool removed;
        lock (_gate) { removed = _open.RemoveAll(hook => hook.Id == input.GetProperty("hook").GetString()) > 0; }
        if (removed) { _answers.Writer.TryWrite(input.GetProperty("answer")); }
    }

    private static PluginInfo Plugin(string id, IPluginState state) => new() { Id = id, Source = new PluginSourceBuiltin(), Features = new PluginFeatures(), State = state };

    public static OpenCodeApiException Unavailable() =>
        new("unavailable", 400, new RpcError { Type = "rpc.unavailable", Message = "RPC is unavailable" }, null);
}
