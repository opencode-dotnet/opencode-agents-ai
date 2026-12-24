using System.Diagnostics;
using System.Text;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>Finds the bridge in a directory of the OpenCode server, and installs it there when the application allows it.</summary>
/// <param name="client">The connected client.</param>
/// <param name="install">Whether the bridge may be written into the session's directory.</param>
/// <param name="limit">How long the bridge may take to answer.</param>
internal sealed class BridgeSetup(OpenCodeClient client, bool install, TimeSpan limit)
{
    private const string Folder = $".opencode/plugins/{BridgeProtocol.PluginId}";

    /// <summary>OpenCode loads the plugins of a directory after the first request for it.</summary>
    public static readonly TimeSpan LoadLimit = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(250);

    public OpenCodeClient Client => client;

    public TimeSpan Limit => limit;

    /// <summary>The folder beside the application to which the build copies the bridge.</summary>
    public static string LocalFolder()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "opencode-plugin");
        return File.Exists(Path.Combine(folder, "index.ts"))
            ? folder
            : throw new InvalidOperationException($"The bridge is not in '{folder}'. The build copies it there from this package.");
    }

    /// <exception cref="InvalidOperationException">The bridge does not answer in the directory.</exception>
    public async Task EnsureAsync(string directory, CancellationToken cancellationToken)
    {
        // Another run, or the server's own configuration, can have loaded it already.
        if (await AnswersAsync(directory, cancellationToken).ConfigureAwait(false)) { return; }
        var failure = await FailureAsync(directory, cancellationToken).ConfigureAwait(false);
        if (install && failure is null)
        {
            await WriteAsync(directory, cancellationToken).ConfigureAwait(false);
            if (await AnswersAsync(directory, cancellationToken, written: true).ConfigureAwait(false)) { return; }
            failure = await FailureAsync(directory, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException((failure, install) switch
        {
            ({ } failed, _) => $"OpenCode could not start this package's bridge in '{directory}': {failed.Error}",
            (null, true) => $"The bridge was written to '{Folder}' in '{directory}', but OpenCode did not load it. Plugins, the project's configuration or the file watcher can be switched off in the server.",
            _ => $"The options '{nameof(OpenCodeAgentOptions.Hooks)}', '{nameof(OpenCodeAgentOptions.Providers)}', '{nameof(OpenCodeAgentOptions.Agents)}', '{nameof(OpenCodeAgentOptions.Skills)}' and '{nameof(OpenCodeAgentOptions.McpServersPerSession)}' need version {BridgeProtocol.Version} of this package's bridge in the OpenCode server, and it does not answer in '{directory}'. " +
                $"Start the server with {nameof(OpenCodeServerOptions)}.{nameof(OpenCodeServerOptionsExtensions.AddAgentBridge)}(), or set {nameof(OpenCodeAgentOptions.InstallBridge)} for a server that already runs.",
        });
    }

    /// <summary>Whether the bridge answers in a directory. It waits while OpenCode loads the plugins there.</summary>
    /// <param name="directory">The directory on the server.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="written">The bridge was just written there, so OpenCode needs time to find it.</param>
    public async Task<bool> AnswersAsync(string directory, CancellationToken cancellationToken, bool written = false)
    {
        for (var clock = Stopwatch.StartNew(); ;)
        {
            if (await SaysHelloAsync(directory, cancellationToken).ConfigureAwait(false)) { return true; }
            // An active bridge that does not answer is loaded again at this moment.
            var states = await FindAsync(directory, cancellationToken).ConfigureAwait(false);
            var loading = states is null || states.Any(state => state is PluginStateActive) || (written && states.Count == 0);
            if (!loading || clock.Elapsed.Ticks > (written ? limit.Ticks * 3 : limit.Ticks))
            {
                return await SaysHelloAsync(directory, cancellationToken).ConfigureAwait(false);
            }

            await Task.Delay(Pause, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<PluginStateFailed?> FailureAsync(string directory, CancellationToken cancellationToken) =>
        (await FindAsync(directory, cancellationToken).ConfigureAwait(false))?.OfType<PluginStateFailed>().FirstOrDefault();

    private async Task<bool> SaysHelloAsync(string directory, CancellationToken cancellationToken)
    {
        try
        {
            await client.Rpc.CallAsync(BridgeProtocol.Hello, new BridgeAsk(null), new LocationSelector { Directory = directory }, cancellationToken: cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (OpenCodeRpcException error) when (error.ErrorType == BridgeProtocol.Unavailable)
        {
            return false;
        }
    }

    /// <summary>The bridge in OpenCode's list of plugins: more than one state when it is there twice, or null while OpenCode loads the first ones.</summary>
    private async Task<IReadOnlyList<IPluginState>?> FindAsync(string directory, CancellationToken cancellationToken)
    {
        var list = await client.Plugins.ListPluginsAsync(new PluginListRequest { Location = new LocationSelector { Directory = directory } }, cancellationToken: cancellationToken).ConfigureAwait(false);
        return list.Plugins.Count == 0 ? null : [.. list.Plugins.Where(plugin => plugin.Id == BridgeProtocol.PluginId).Select(plugin => plugin.State)];
    }

    private async Task WriteAsync(string directory, CancellationToken cancellationToken)
    {
        var plugin = await File.ReadAllBytesAsync(Path.Combine(LocalFolder(), "index.ts"), cancellationToken).ConfigureAwait(false);
        try
        {
            // First, so that git never sees the plugin.
            await WriteFileAsync(directory, ".gitignore", Encoding.UTF8.GetBytes("*\n"), cancellationToken).ConfigureAwait(false);
            await WriteFileAsync(directory, "index.ts", plugin, cancellationToken).ConfigureAwait(false);
        }
        catch (OpenCodeApiException error)
        {
            throw new InvalidOperationException($"OpenCode could not write the bridge to '{Folder}' in '{directory}'. It needs write access there.", error);
        }
    }

    private async Task WriteFileAsync(string directory, string name, byte[] bytes, CancellationToken cancellationToken)
    {
        using var content = new MemoryStream(bytes);
#pragma warning disable OPENCODE001 // The SDK marks the server's file write as experimental. Nothing else reaches a server on another machine.
        await client.Experimental.WriteFileAsync(
            new ExperimentalFsWriteRequest { Path = $"{Folder}/{name}", Location = new LocationSelector { Directory = directory } },
            content, cancellationToken: cancellationToken).ConfigureAwait(false);
#pragma warning restore OPENCODE001
    }
}
