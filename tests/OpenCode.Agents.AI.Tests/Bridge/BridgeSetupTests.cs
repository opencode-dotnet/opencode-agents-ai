using System.Text;
using NSubstitute;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using Testably.Abstractions;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class BridgeSetupTests
{
    private const string Directory = "/work/project";
    private static readonly RealFileSystem FileSystem = new();
    private readonly FakeOpenCode _fake = new();
    private readonly FakeBridge _bridge = new();
    private readonly List<(string? Directory, string Path, string Content)> _written = [];

    public BridgeSetupTests()
    {
        _fake.Client.Rpc.Returns(_bridge.Rpc);
        _fake.Client.Plugins.Returns(_bridge.Plugins);
    }

    [Test]
    [Arguments("it answers")]
    [Arguments("OpenCode still loads its plugins")]
    [Arguments("OpenCode loads the bridge again")]
    public async Task EnsureAsync_Should_Write_Nothing_When_The_Server_Has_The_Bridge(string state)
    {
        OnWrite(() => { });
        if (state != "it answers") { _bridge.Without.Add(Directory); }
        _bridge.States = state == "OpenCode still loads its plugins" ? null : [new PluginStateActive(), new PluginStateFailed { Error = "Duplicate plugin ID" }];
        _bridge.Listed = () => _bridge.Without.Remove(Directory);

        await EnsureAsync(install: true);

        await Assert.That(_written).IsEmpty();
    }

    [Test]
    public async Task EnsureAsync_Should_Install_The_Bridge_And_Wait_For_It()
    {
        _bridge.Without.Add(Directory);
        OnWrite(() => _bridge.Listed = () => _bridge.Without.Remove(Directory));

        await EnsureAsync(install: true);

        await Assert.That(_written).IsEquivalentTo(new (string?, string, string)[]
        {
            (Directory, ".opencode/plugins/opencode-agents-ai-bridge-2/.gitignore", "*\n"),
            (Directory, ".opencode/plugins/opencode-agents-ai-bridge-2/index.ts", await PluginAsync()),
        }, CollectionOrdering.Matching);
    }

    [Test]
    [Arguments("not allowed", "The options 'Hooks', 'Providers', 'Agents', 'Skills' and 'McpServersPerSession' need version 2 of this package's bridge in the OpenCode server, and it does not answer in '/work/project'. Start the server with OpenCodeServerOptions.AddAgentBridge(), or set InstallBridge for a server that already runs.")]
    [Arguments("no write access", "OpenCode could not write the bridge to '.opencode/plugins/opencode-agents-ai-bridge-2' in '/work/project'. It needs write access there.")]
    [Arguments("not loaded", "The bridge was written to '.opencode/plugins/opencode-agents-ai-bridge-2' in '/work/project', but OpenCode did not load it. Plugins, the project's configuration or the file watcher can be switched off in the server.")]
    [Arguments("it fails", "OpenCode could not start this package's bridge in '/work/project': no such hook")]
    public async Task EnsureAsync_Should_Say_Why_The_Bridge_Does_Not_Work(string problem, string expected)
    {
        _bridge.Without.Add(Directory);
        OnWrite(() =>
        {
            if (problem == "no write access") { throw new OpenCodeApiException("denied", 500, null, null); }
            if (problem == "it fails") { _bridge.States = [new PluginStateFailed { Error = "no such hook" }]; }
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => EnsureAsync(install: problem != "not allowed", problem == "not loaded" ? TimeSpan.Zero : null));

        await Assert.That(failure?.Message).IsEqualTo(expected);
    }

    /// <summary>The plugin has the names of its version in its own file.</summary>
    [Test]
    public async Task The_Plugin_Should_Have_The_Version_That_The_Package_Asks_For() =>
        await Assert.That(await PluginAsync()).Contains($"const VERSION = \"{BridgeProtocol.Version}\"\nconst ID = `opencode-agents-ai-bridge-${{VERSION}}`\n");

    private static async Task<string> PluginAsync()
    {
        using var reader = new StreamReader(FileSystem.File.OpenRead(FileSystem.Path.Combine(BridgeSetup.LocalFolder(), "index.ts")));
        return await reader.ReadToEndAsync();
    }

    private Task EnsureAsync(bool install, TimeSpan? limit = null) =>
        new BridgeSetup(_fake.Client, install, limit ?? TimeSpan.FromMinutes(1)).EnsureAsync(Directory, CancellationToken.None);

    private void OnWrite(Action then)
    {
#pragma warning disable OPENCODE001 // ExperimentalClient is the documented experimental test seam.
        _fake.Experimental.WriteFileAsync(Arg.Any<ExperimentalFsWriteRequest>(), Arg.Any<Stream>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(async call =>
        {
            var request = call.Arg<ExperimentalFsWriteRequest>();
            using var content = new MemoryStream();
            await call.Arg<Stream>().CopyToAsync(content);
            _written.Add((request.Location?.Directory, request.Path, Encoding.UTF8.GetString(content.ToArray())));
            if (request.Path.EndsWith("index.ts", StringComparison.Ordinal)) { then(); }
            return new ExperimentalFsWriteResponse { Status = 200, File = new FileSystemWrite { Path = request.Path }, Location = new LocationPublicRef { Directory = Directory } };
        });
#pragma warning restore OPENCODE001 // The arrangement of the file write ends here.
    }
}
