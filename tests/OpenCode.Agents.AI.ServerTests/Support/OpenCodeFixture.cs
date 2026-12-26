using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using Testably.Abstractions;
using TUnit.Core.Interfaces;

namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>Two real OpenCode servers that read nothing of this machine: one with the bridge, and one without it and with <c>full_codemode</c>.</summary>
public sealed class OpenCodeFixture : IAsyncInitializer, IAsyncDisposable
{
    private const string Executable = "OPENCODE_CLI";
    internal const string EnvironmentKey = "environment-key";
    /// <summary>What OpenCode looks for in every folder above a session's directory. <c>.claude</c> is switched off, because many home folders have one.</summary>
    private static readonly string[] ConfigurationNames = [".agents", ".opencode", "opencode.json", "opencode.jsonc", "AGENTS.md"];

    /// <summary>All that a server gets of the environment, besides what <see cref="Boundary"/> sets.</summary>
    private static readonly HashSet<string> Kept = new(
        ["PATH", "PATHEXT", "SystemRoot", "windir", "SystemDrive", "ComSpec", "OS", "NUMBER_OF_PROCESSORS", "PROCESSOR_ARCHITECTURE", "ProgramFiles", "ProgramFiles(x86)", "LANG", "SHELL", "TERM", "USER", "USERNAME"],
        StringComparer.OrdinalIgnoreCase);

    internal static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(1);
    internal static readonly RealFileSystem FileSystem = new();
    private readonly string _root = FileSystem.Path.Combine(FileSystem.Path.GetTempPath(), "opencode-agents-ai-" + Guid.NewGuid().ToString("N"));
    private readonly ScriptedModel _model = new();
    private OpenCodeServer? _server;
    private OpenCodeServer? _bare;
    private HttpClient? _http;

    internal OpenCodeServer Server => _server ?? throw new InvalidOperationException("The fixture did not start.");

    internal OpenCodeServer Bare => _bare ?? throw new InvalidOperationException("The fixture did not start.");

    /// <summary>An empty page. A script has no timer, but it can fetch this one between two attempts.</summary>
    internal Uri EmptyPage => _model.Address;

    /// <summary>All that the model got to read.</summary>
    internal IEnumerable<string> ModelRequests => _model.Requests;

    /// <summary>The headers of all requests to the model.</summary>
    internal IEnumerable<NameValueCollection> ModelHeaders => _model.Headers;

    /// <summary>The path of OpenCode's program.</summary>
    internal string Program { get; private set; } = "";

    public async Task InitializeAsync()
    {
        var executable = Environment.GetEnvironmentVariable(Executable) is { Length: > 0 } path && FileSystem.File.Exists(path)
            ? path
            : throw new InvalidOperationException($"Set {Executable} to the path of the OpenCode executable.");
        Program = executable;
        RefuseConfigurationOfTheMachine();
        foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>().Where(name => !Kept.Contains(name)).ToArray()) { Environment.SetEnvironmentVariable(name, null); }

        _server = await StartAsync(executable, "server", options => options.AddAgentBridge());
        _bare = await StartAsync(executable, "bare", options => options, fullCodeMode: true);
    }

    public async ValueTask DisposeAsync()
    {
        _http?.Dispose();
        if (_server is not null) { await _server.DisposeAsync(); }
        if (_bare is not null) { await _bare.DisposeAsync(); }
        await _model.DisposeAsync();
        if (FileSystem.Directory.Exists(_root)) { FileSystem.Directory.Delete(_root, recursive: true); }
    }

    /// <summary>How many requests to the model wait for an answer that does not come.</summary>
    internal int SilentRequests => _model.Silent;

    /// <summary>One more server for a test that ends it. The next one of the same name goes on with its data.</summary>
    internal Task<OpenCodeServer> StartAnotherAsync(string name = "another") => StartAsync(Program, name, options => options);

    /// <summary>A new directory for one test.</summary>
    internal string NewDirectory() => FileSystem.Directory.CreateDirectory(FileSystem.Path.Combine(_root, "work", Guid.NewGuid().ToString("N"))).FullName;

    /// <summary>An agent that works in <paramref name="directory"/> with the scripted model.</summary>
    /// <param name="client">The client of one of the servers.</param>
    /// <param name="directory">The directory of its sessions.</param>
    /// <param name="hooks">The hooks, or null for an application without them.</param>
    /// <param name="codeMode">Whether the model gets <c>execute</c> instead of the single tools.</param>
    /// <param name="more">More options.</param>
    /// <param name="loggerFactory">Where the agent logs.</param>
    /// <param name="id">The ID and the name. A workflow names its step after them.</param>
    internal static OpenCodeAgent Agent(OpenCodeClient client, string directory, OpenCodeHooks? hooks, bool codeMode = false, Action<OpenCodeAgentOptions>? more = null, ILoggerFactory? loggerFactory = null, string? id = null)
    {
        var options = new OpenCodeAgentOptions
        {
            Directory = directory,
            Model = new ModelRef { ProviderId = "p", Id = "m" },
            Permissions = [new PermissionRule { Action = "execute", Resource = "*", Effect = codeMode ? PermissionEffect.Allow : PermissionEffect.Deny }],
            Hooks = hooks,
        };
        more?.Invoke(options);
        return new OpenCodeAgent(client, options, id: id, name: id, loggerFactory: loggerFactory);
    }

    /// <summary>What the caller of the run gets as the results of the tools.</summary>
    internal static string Results(Microsoft.Agents.AI.AgentResponse response) =>
        string.Join('\n', response.Messages.SelectMany(message => message.Contents).OfType<FunctionResultContent>().Select(content => content.Result?.ToString()));

    /// <summary>The stored messages of a session as the server sends them.</summary>
    internal async Task<string> StoredAsync(string sessionId)
    {
        return await Http.GetStringAsync(new Uri($"/api/session/{sessionId}/message", UriKind.Relative));
    }

    /// <summary>What the server's API answers in a directory.</summary>
    internal async Task<IReadOnlyList<string>> ShowAsync(string directory, params string[] endpoints)
    {
        return await Task.WhenAll(endpoints.Select(endpoint => Http.GetStringAsync(Api(directory, endpoint))));
    }

    /// <summary>
    /// Waits until the server has read a change of the directory's configuration. OpenCode cannot show a model whose provider says that it has
    /// no key and is changed by the configuration, so an error also says that the change has arrived.
    /// </summary>
    internal async Task WaitUntilShownAsync(string directory, string endpoint, string text)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < HangGuard;)
        {
            using var response = await Http.GetAsync(Api(directory, endpoint));
            if (response.StatusCode == HttpStatusCode.InternalServerError || (await response.Content.ReadAsStringAsync()).Contains(text, StringComparison.Ordinal)) { return; }
        }

        throw new TimeoutException($"The server does not show '{text}'.");
    }

    /// <summary>Waits until the server does not show a text any more.</summary>
    internal async Task WaitUntilGoneAsync(string directory, string endpoint, string text)
    {
        for (var clock = Stopwatch.StartNew(); clock.Elapsed < HangGuard;)
        {
            if (!(await Http.GetStringAsync(Api(directory, endpoint))).Contains(text, StringComparison.Ordinal)) { return; }
        }

        throw new TimeoutException($"The server still shows '{text}'.");
    }

    private static Uri Api(string directory, string endpoint) => new($"/api/{endpoint}?location%5Bdirectory%5D={Uri.EscapeDataString(directory)}", UriKind.Relative);

    /// <summary>Collects the server's events as they arrive, until it is cancelled.</summary>
    internal async Task ListenAsync(ConcurrentQueue<string> events, CancellationToken cancellationToken)
    {
        using var response = await Http.GetAsync(new Uri("/api/event", UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        using var end = cancellationToken.Register(response.Dispose);
        while (await reader.ReadLineAsync(CancellationToken.None) is { } line) { events.Enqueue(line); }
        // A response that is disposed of during a read fails the read or ends it.
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>The files of the servers that have a text, also those that a server holds open. A server locks its lock file and the index of its database, which has no content.</summary>
    internal async Task<IReadOnlyList<string>> FilesWithAsync(string text)
    {
        var found = new List<string>();
        foreach (var path in FileSystem.Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories).Where(path => !path.EndsWith(".lock", StringComparison.Ordinal) && !path.EndsWith("-shm", StringComparison.Ordinal)))
        {
            using var reader = new StreamReader(FileSystem.File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete), Encoding.ASCII);
            if ((await reader.ReadToEndAsync()).Contains(text, StringComparison.Ordinal)) { found.Add(path); }
        }

        return found;
    }

    private HttpClient Http => _http ??= Connect();

    private HttpClient Connect()
    {
        var http = new HttpClient { BaseAddress = Server.Endpoint };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes("opencode:" + Server.Password)));
        return http;
    }

    /// <summary>The text of a file, or null without the file.</summary>
    internal static async Task<string?> ReadAsync(string directory, string name)
    {
        var path = FileSystem.Path.Combine(directory, name);
        if (!FileSystem.File.Exists(path)) { return null; }
        using var reader = new StreamReader(FileSystem.File.OpenRead(path));
        return await reader.ReadToEndAsync();
    }

    /// <summary>.NET Framework has no <see cref="string.Replace(string, string)"/> that names its comparison.</summary>
    internal static string Replace(string text, string old, string replacement) => string.Join(replacement, text.Split([old], StringSplitOptions.None));

    internal static async Task WaitForFileAsync(string directory, string name)
    {
        var path = FileSystem.Path.Combine(directory, name);
        for (var clock = Stopwatch.StartNew(); !FileSystem.File.Exists(path);)
        {
            if (clock.Elapsed > HangGuard) { throw new TimeoutException($"Nobody wrote '{name}'."); }
            await Task.Yield();
        }
    }

    internal static Task WriteAsync(string directory, string name, string text) => Task.Run(() =>
    {
        var path = FileSystem.Path.Combine(directory, name);
        FileSystem.Directory.CreateDirectory(FileSystem.Path.GetDirectoryName(path)!); // The path has a directory.
        FileSystem.File.WriteAllText(path, text);
    });

    /// <summary>Waits until no session works in a directory: the one of a run, and its subagents.</summary>
    internal static async Task WaitUntilIdleAsync(OpenCodeClient client, string directory)
    {
        while (true)
        {
            var working = new List<string>();
            foreach (var id in (await client.Sessions.GetActiveAsync()).Active.Keys)
            {
                if ((await client.Sessions.GetSessionClient(id).GetAsync()).Session.Location.Directory == directory) { working.Add(id); }
            }

            if (working.Count == 0) { return; }
#pragma warning disable OPENCODE001 // The SDK marks the wait for a session as experimental.
            foreach (var id in working) { await client.Experimental.WaitForSessionAsync(id); }
#pragma warning restore OPENCODE001
        }
    }

    private static void RefuseConfigurationOfTheMachine()
    {
        var folder = OperatingSystem.IsWindows() ? FileSystem.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "opencode") : "/etc/opencode";
        var above = FileSystem.DirectoryInfo.New(FileSystem.Path.GetTempPath());
        var found = new List<string> { folder };
        for (; above is not null; above = above.Parent) { found.AddRange(ConfigurationNames.Select(name => FileSystem.Path.Combine(above.FullName, name))); }
        if (found.Find(path => FileSystem.Directory.Exists(path) || FileSystem.File.Exists(path)) is { } configuration) { throw new InvalidOperationException($"OpenCode would read '{configuration}' in these tests. Set TMP or TMPDIR to a folder without configuration above it."); }
        if (!OperatingSystem.IsWindows()) { return; }
        using var policy = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\opencode");
        if (policy is not null) { throw new InvalidOperationException("A policy of this machine sets the configuration of OpenCode."); }
    }

    private async Task<OpenCodeServer> StartAsync(string executable, string name, Func<OpenCodeServerOptions, OpenCodeServerOptions> prepare, bool fullCodeMode = false)
    {
        var configuration = new JsonObject
        {
            ["plugins"] = new JsonArray("-opencode.provider.lmstudio", "-opencode.provider.ollama", "-opencode.provider.vllm"),
            ["experimental"] = new JsonObject { ["full_codemode"] = fullCodeMode },
            ["policies"] = new JsonArray(Policy("*", "deny"), Policy("p", "allow"), Policy("own-*", "allow")),
            ["providers"] = new JsonObject
            {
                ["p"] = new JsonObject
                {
                    ["package"] = "@opencode/ai/providers/openai-compatible",
                    ["settings"] = new JsonObject { ["baseURL"] = new Uri(_model.Address, "v1").AbsoluteUri, ["apiKey"] = "none" },
                    ["models"] = new JsonObject { ["m"] = new JsonObject() },
                },
            },
        };
        var environment = Boundary(name);
        environment["OPENCODE_CONFIG_CONTENT"] = configuration.ToJsonString();
        return await OpenCodeServer.StartAsync(prepare(new OpenCodeServerOptions
        {
            Command = [executable, "serve"],
            WorkingDirectory = environment["HOME"],
            ReadinessTimeout = TimeSpan.FromMinutes(2),
            Environment = environment,
        }));
    }

    private static JsonObject Policy(string provider, string effect) => new() { ["action"] = "provider.use", ["resource"] = provider, ["effect"] = effect };

    /// <summary>Points everything that a server reads or writes into the run's own root.</summary>
    private Dictionary<string, string> Boundary(string name)
    {
        string Folder(string folder) => FileSystem.Directory.CreateDirectory(FileSystem.Path.Combine(_root, name, folder)).FullName;
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["OPENCODE_DISABLE_AUTOUPDATE"] = "1",
            // Keys of the server's owner, for which nobody asks.
            ["OPENAI_API_KEY"] = EnvironmentKey,
            ["ANTHROPIC_API_KEY"] = EnvironmentKey,
            ["GEMINI_API_KEY"] = EnvironmentKey,
            ["AZURE_OPENAI_API_KEY"] = EnvironmentKey,
            ["OPENCODE_DISABLE_CLAUDE_CODE"] = "1",
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["NO_PROXY"] = "127.0.0.1",
        };
        foreach (var variable in new[] { "HOME", "USERPROFILE", "OPENCODE_TEST_HOME" }) { environment[variable] = Folder("home"); }
        foreach (var variable in new[] { "TEMP", "TMP", "TMPDIR" }) { environment[variable] = Folder("temp"); }
        foreach (var variable in new[] { "APPDATA", "LOCALAPPDATA", "ProgramData", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_STATE_HOME" }) { environment[variable] = Folder(variable); }
        return environment;
    }
}
