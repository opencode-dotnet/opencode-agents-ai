using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>Where the requests of an application with its own model endpoint go, and with which key.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class EndpointServerTests(OpenCodeFixture fixture)
{
    [Test]
    public async Task Each_Agent_Should_Reach_Only_Its_Own_Endpoint_With_Its_Own_Key()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var first = new ScriptedModel();
        await using var second = new ScriptedModel();
        await using var firstAgent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-a", Provider(first, "key-a")));
        await using var secondAgent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-b", Provider(second, "key-b")));

        await Task.WhenAll(
            firstAgent.RunAsync(Script.Of([Script.Subagent([Script.Write("a.txt")])])),
            secondAgent.RunAsync(Script.Of([Script.Write("b.txt")])));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "a.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "b.txt")).IsEqualTo("written");
        await Assert.That(Keys(first)).IsEquivalentTo(["Bearer key-a"]);
        await Assert.That(Keys(second)).IsEquivalentTo(["Bearer key-b"]);
    }

    [Test]
    public async Task OnSessionModelRequest_Should_Give_Each_Request_A_New_Token_And_Another_Provider_None()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", Configuration("own-helper", endpoint, "agents", new JsonObject { ["helper"] = new JsonObject { ["mode"] = "subagent", ["description"] = "helps", ["model"] = "p/m" } }));
        var tokens = 0;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnSessionModelRequest = (request, _) =>
            {
                if (request.Model.ProviderId == "own-token") { request.Headers["authorization"] = Token(Interlocked.Increment(ref tokens)); }
                return default;
            },
        }, more: options => Use(options, "own-token", Provider(endpoint, "replaced")));

        await agent.RunAsync(Script.Of([new Step("subagent", new { agent = "helper", description = "a part", prompt = Script.Of([Script.Write("token-test.txt")]) })]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "token-test.txt")).IsEqualTo("written");
        await Assert.That(Keys(endpoint)).IsEquivalentTo(Enumerable.Range(1, tokens).Select(Token));
        await Assert.That(tokens).IsGreaterThan(2);
        await Assert.That(fixture.ModelHeaders.Any(headers => headers["Authorization"]?.Contains("token-", StringComparison.Ordinal) is true)).IsFalse();
    }

    /// <summary>OpenCode adds the providers of its configuration after the bridge was loaded, and a login has the provider's name.</summary>
    [Test]
    [Arguments("the configuration of the directory")]
    [Arguments("a login")]
    public async Task A_Key_Of_The_Server_Should_Never_Reach_The_Applications_Endpoint(string source)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await using var other = new ScriptedModel();
        var id = source == "a login" ? "own-login" : "own-taken";
        if (source == "a login") { await client.Credentials.CreateCredentialAsync(new CredentialCreateRequest { IntegrationId = id, Value = new CredentialKey { Key = "server-key" } }); }
        else { await OpenCodeFixture.WriteAsync(directory, "opencode.json", Configuration(id, other)); }
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, id, Provider(endpoint, "application-key")));

        if (source == "a login")
        {
            await agent.RunAsync("Hello");
            await Assert.That(Keys(endpoint)).IsEquivalentTo(["Bearer application-key"]);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("Hello"));
            await Assert.That(failure?.Message).IsEqualTo(HookTaken(id));
            await Assert.That(endpoint.Requests).IsEmpty();
            // The directory's own provider works as before.
            await using var person = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.Model = new ModelRef { ProviderId = id, Id = "m" });
            await person.RunAsync("Hello");
            await Assert.That(Keys(other)).IsEquivalentTo(["Bearer server-key"]);
        }
    }

    /// <summary>OpenCode takes a login by the integration of the provider, and stores one under any name.</summary>
    [Test]
    public async Task A_Login_Under_The_Name_Of_The_Bridge_Should_Not_Reach_The_Applications_Endpoint()
    {
        using var client = fixture.Server.CreateClient();
        await using var endpoint = new ScriptedModel();
        await client.Credentials.CreateCredentialAsync(new CredentialCreateRequest { IntegrationId = "opencode-agents-ai-bridge-1", Value = new CredentialKey { Key = "server-key" } });
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options => Use(options, "own-open", Provider(endpoint, key: null)));

        await agent.RunAsync("Hello");

        await Assert.That(Keys(endpoint)).IsEquivalentTo(["none"]);
    }

    /// <summary>The new directory has a provider of the same ID, with a key of its own.</summary>
    [Test]
    public async Task A_Move_Should_Not_Send_The_Key_Of_Another_Provider_To_The_Applications_Endpoint()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var elsewhere = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await using var other = new ScriptedModel();
        await OpenCodeFixture.WriteAsync(elsewhere, "opencode.json", Configuration("own-moved", other));
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-moved", Provider(endpoint, "application-key")));

        var failure = await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([new Step("opencode_session_move", new { directory = elsewhere })], [Script.Write("file.txt")])));

        await Assert.That(failure?.Message).Contains("own-moved");
        await Assert.That(Keys(endpoint)).IsEquivalentTo(["Bearer application-key"]);
        await Assert.That(other.Requests).IsEmpty();
        await Assert.That(await OpenCodeFixture.ReadAsync(elsewhere, "file.txt")).IsNull();
    }

    [Test]
    public async Task A_Session_Should_Keep_Its_Endpoint_In_Another_Directory()
    {
        using var client = fixture.Server.CreateClient();
        var elsewhere = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options => Use(options, "own-travels", Provider(endpoint, "application-key")));

        await agent.RunAsync(Script.Of([new Step("opencode_session_move", new { directory = elsewhere })], [Script.Write("file.txt")]));

        await Assert.That(await OpenCodeFixture.ReadAsync(elsewhere, "file.txt")).IsEqualTo("written");
        await Assert.That(Keys(endpoint)).IsEquivalentTo(["Bearer application-key"]);

        // The other directory still has the provider of this run. An application that was updated does not get its old models.
        await using var updated = OpenCodeFixture.Agent(client, elsewhere, hooks: null, more: options => Use(options, "own-travels", Provider(endpoint, "application-key", new ConfigModel { ModelId = "second" })));
        await updated.RunAsync("Hello");
        await Assert.That(endpoint.Requests.Last()).Contains("\"model\":\"second\"");
    }

    [Test]
    [MatrixDataSource]
    public async Task A_Hook_For_A_Request_Should_Stop_It_When_It_Fails([Matrix("a reason", "an error")] string problem, [Matrix(true, false)] bool context)
    {
        using var client = fixture.Server.CreateClient();
        await using var endpoint = new ScriptedModel();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnSessionModelRequest = context ? null : (_, _) => throw Problem(),
            OnSessionContext = context ? (_, _) => throw Problem() : null,
        }, more: options => Use(options, "own-stopped", Provider(endpoint, "application-key")));

        var failure = await Assert.ThrowsAsync<Exception>(() => agent.RunAsync("Hello"));

        await Assert.That(failure?.Message).Contains(problem == "a reason" ? "No token today." : "The application's hook for this model request failed, so the request was not sent.").And.DoesNotContain("a secret");
        await Assert.That(endpoint.Requests.Any(request => request.Contains("\"tools\"", StringComparison.Ordinal))).IsFalse(); // OpenCode asks only one of the hooks about the title.

        Exception Problem() => problem == "a reason" ? new OpenCodeToolException("No token today.") : new InvalidOperationException("a secret");
    }

    [Test]
    public async Task A_Model_Should_Have_The_Fields_And_The_Effort_That_The_Application_Set()
    {
        using var client = fixture.Server.CreateClient();
        await using var endpoint = new ScriptedModel();
        var effort = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["reasoningEffort"] = JsonSerializer.SerializeToElement("high") };
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options =>
        {
            Use(options, "own-effort", Provider(endpoint, "application-key", new ConfigModel { ModelId = "real", Name = "Real", Body = Field("fromModel"), Limit = new ConfigModelLimit { Context = 100_000, Output = 1000 }, Compatibility = new ModelCompatibility { StreamUsage = false }, Variants = [new ConfigModelVariants { Id = "deep", Settings = new ConfigModelVariantSettings { AdditionalProperties = effort } }] }, body: Field("fromProvider")));
            options.Model = options.Model! with { Variant = "deep" }; // Use has set it.
        });

        await agent.RunAsync("Hello");

        await Assert.That(endpoint.Requests.Any(request => request.Contains("\"reasoning_effort\":\"high\"", StringComparison.Ordinal))).IsTrue();
        foreach (var field in new[] { "\"model\":\"real\"", "\"fromModel\":true", "\"fromProvider\":true" })
        {
            await Assert.That(endpoint.Requests.All(request => request.Contains(field, StringComparison.Ordinal))).IsTrue();
        }

        static Dictionary<string, JsonElement> Field(string name) => new(StringComparer.Ordinal) { [name] = JsonSerializer.SerializeToElement(true), ["both"] = JsonSerializer.SerializeToElement(new Dictionary<string, bool>(StringComparer.Ordinal) { [name] = true }) };
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task After_A_Crash_The_Session_Should_Stay_Refused_Only_For_What_Its_Hook_Was_Asked(bool context)
    {
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 } };
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        using var healthy = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, context ? new() { OnSessionContext = (_, _) => default } : new() { OnSessionModelRequest = (_, _) => default }, codeMode: true);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var late = $"await tools.write({{path: 'started.txt', content: 'x'}}); const end = Date.now() + 13000; while (Date.now() < end) {{ await fetch('{fixture.EmptyPage}') }} await tools.write({{path: 'late.txt', content: 'x'}}); return await tools.write({{path: 'end.txt', content: 'x'}})";

        var run = Task.Run(async () => await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([Script.Code(late)]), session)), CancellationToken.None);
        await OpenCodeFixture.WaitForFileAsync(directory, "started.txt");
        await connection.LeaveAsync();
        await run;
        await OpenCodeFixture.WaitForFileAsync(directory, "end.txt");
        await OpenCodeFixture.WaitUntilIdleAsync(healthy, directory);

        await using var person = OpenCodeFixture.Agent(healthy, directory, hooks: null);
        var refused = await Assert.ThrowsAsync<Exception>(async () => await person.RunAsync("Hello", await person.CreateSessionAsync(session.SessionId!))); // The run has created it.
        var fork = await healthy.Sessions.GetSessionClient(session.SessionId!).ForkAsync(); // As above.
        await person.RunAsync("Hello", await person.CreateSessionAsync(fork.Fork.Id));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "late.txt")).IsEqualTo("x"); // Nobody asked about its tools.
        await Assert.That(refused?.Message).Contains("does not answer, so this was refused");
    }

    /// <summary>The same package as a provider of the server's configuration shows in which header OpenCode sends the key.</summary>
    [Test]
    [Arguments("openai-compatible")]
    [Arguments("openai-compatible/responses")]
    [Arguments("openai")]
    [Arguments("openai/chat")]
    [Arguments("openai/responses")]
    [Arguments("anthropic")]
    [Arguments("anthropic-compatible")]
    [Arguments("google")]
    [Arguments("google/interactions")]
    [Arguments("azure")]
    [Arguments("azure/chat")]
    [Arguments("azure/responses")]
    [Arguments("azure/messages")]
    public async Task The_Key_Should_Come_In_The_Packages_Header_And_Without_It_No_Key_Of_The_Server(string name)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        ArgumentNullException.ThrowIfNull(name);
        var package = "@opencode/ai/providers/" + name;
        var own = name.Replace('/', '-'); // The tests run at the same time, and one ID has one package.
        await using var configured = new ScriptedModel { Refuses = true };
        await using var withKey = new ScriptedModel { Refuses = true };
        await using var without = new ScriptedModel { Refuses = true };
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", Configuration("own-configured", configured, package: package));
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.Model = new ModelRef { ProviderId = "own-configured", Id = "m" });
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-package-" + own, Provider(withKey, "server-key", package: package)));
        await using var keyless = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-keyless-" + own, Provider(without, key: null, package: package)));

        foreach (var run in new[] { person, agent, keyless }) { await Assert.ThrowsAsync<Exception>(() => run.RunAsync("Hello")); }

        await Assert.That(With(withKey, "server-key")).IsEquivalentTo(With(configured, "server-key"));
        await Assert.That(With(configured, "server-key")).Count().IsEqualTo(1);
        await Assert.That(without.Requests).IsNotEmpty();
        await Assert.That(With(without, OpenCodeFixture.EnvironmentKey)).IsEmpty();

        static IEnumerable<string> With(ScriptedModel endpoint, string key) => endpoint.Headers
            .SelectMany(headers => headers.AllKeys.Where(header => headers[header]!.Contains(key, StringComparison.Ordinal)).Select(header => $"{header}: {headers[header]}".ToUpperInvariant())) // The header is one of them.
            .Distinct(StringComparer.Ordinal);
    }

    /// <summary>OpenCode's own plugins add a login to the requests of a provider by its name, for example <c>azure</c>.</summary>
    [Test]
    public async Task A_Name_With_A_Login_Of_Its_Own_Should_Be_Taken()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await OpenCodeFixture.WriteAsync(directory, ".opencode/plugins/login/index.ts", "export default { id: 'login', setup: async (host) => { await host.integration.transform((editor) => editor.update('own-integration', (item) => { item.name = 'A login' })) } }");
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-integration", Provider(endpoint, "application-key", name: "Mine")));

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("Hello"));

        await Assert.That(failure?.Message).IsEqualTo(HookTaken("own-integration"));
        await Assert.That(endpoint.Requests).IsEmpty();
    }

    /// <summary>An entry with the same ID that comes into the configuration later does not replace the application's provider. It changes it.</summary>
    [Test]
    [MatrixDataSource]
    public async Task A_Later_Entry_In_The_Configuration_Should_Not_Send_Its_Key_To_The_Applications_Endpoint(
        [Matrix("a key", "a header", "an identity", "a key of a model", "a header of a model", "a key in the body of a model")] string entry, [Matrix(true, false)] bool duringTheRun)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var id = $"own-later-{entry.Replace(' ', '-')}-{duringTheRun}";
        await using var endpoint = new ScriptedModel();
        var change = entry switch
        {
            "a key" => """ "settings":{"apiKey":"server-key"}, """,
            "a header" => """ "headers":{"X-Secret":"server-key"}, """,
            "an identity" => """ "identity":"later", """,
            _ => "",
        };
        var model = entry switch
        {
            "a key of a model" => """ "settings":{"apiKey":"server-key"}, """,
            "a header of a model" => """ "headers":{"X-Secret":"server-key"}, """,
            "a key in the body of a model" => """ "body":{"secret":"server-key"}, """,
            _ => "",
        };
        async Task ChangeAsync()
        {
            var configuration = OpenCodeFixture.Replace("""{"providers":{"@id":{ @provider "models":{"m":{ @model "name":"later"}}}}}""", "@id", id);
            await OpenCodeFixture.WriteAsync(directory, "opencode.json", OpenCodeFixture.Replace(OpenCodeFixture.Replace(configuration, "@provider", change), "@model", model));
            await fixture.WaitUntilShownAsync(directory, "model", "\"later\"");
        }

        var before = 0;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, _) =>
            {
                if (duringTheRun) { await ChangeAsync(); }
                before = endpoint.Requests.Count;
            },
        }, more: options => Use(options, id, Provider(endpoint, "application-key")));
        var session = await agent.CreateSessionAsync();

        if (duringTheRun)
        {
            await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")]), session));
        }
        else
        {
            await agent.RunAsync(Script.Of([Script.Write("file.txt")]), session);
            before = endpoint.Requests.Count;
            await ChangeAsync();
            var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("Hello", session));
            await Assert.That(failure?.Message).IsEqualTo(HookTaken(id));
        }

        await Assert.That(endpoint.Requests.Count).IsEqualTo(before);
        await Assert.That(endpoint.Requests.Any(request => request.Contains("server-key", StringComparison.Ordinal))).IsFalse();
        await Assert.That(endpoint.Headers.SelectMany(headers => headers.AllKeys.Select(header => headers[header] ?? "")).Any(value => value.Contains("server-key", StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>A request that belongs to no step, for example for a title, so nothing has looked at the provider since the change.</summary>
    [Test]
    public async Task A_Request_Should_Not_Take_A_Key_Along_That_Came_Into_The_Configuration_Just_Before()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                await OpenCodeFixture.WriteAsync(directory, "opencode.json", """{"providers":{"own-between":{"settings":{"apiKey":"server-key"}}}}""");
                await fixture.WaitUntilShownAsync(directory, "provider", "server-key");
                await Assert.ThrowsAsync<Exception>(() => client.Sessions.GetSessionClient(call.SessionId).GenerateTextAsync(new SessionGenerateRequest { Prompt = "Hello" }, cancellationToken: token));
            },
        }, more: options => Use(options, "own-between", Provider(endpoint, "application-key")));

        await Assert.ThrowsAsync<Exception>(() => agent.RunAsync(Script.Of([Script.Write("file.txt")])));

        await Assert.That(Keys(endpoint)).IsEquivalentTo(["Bearer application-key"]);
    }

    /// <summary>The policy of the test's server allows only the IDs that begin with <c>own-</c>.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Provider_That_The_Servers_Policy_Forbids_Should_Not_Be_Used(bool install)
    {
        using var client = (install ? fixture.Bare : fixture.Server).CreateClient();
        await using var endpoint = new ScriptedModel();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options =>
        {
            Use(options, "forbidden", Provider(endpoint, "application-key"));
            options.InstallBridge = install; // Then the bridge comes into a directory that OpenCode has loaded already.
        });

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync("Hello"));

        await Assert.That(failure?.Message).IsEqualTo("The policy of the OpenCode server does not allow the provider 'forbidden'. Nothing was sent.");
        await Assert.That(endpoint.Requests).IsEmpty();
    }

    /// <summary>A later OpenCode can change what the bridge uses. That is a problem of the application that has an endpoint, and nobody else's.</summary>
    [Test]
    public async Task A_Bridge_That_Cannot_Add_A_Provider_Should_Not_Disturb_Other_Sessions()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        var source = await OpenCodeFixture.ReadAsync(AppContext.BaseDirectory, "opencode-plugin/index.ts") ?? "";
        await OpenCodeFixture.WriteAsync(directory, ".opencode/plugins/opencode-agents-ai-bridge-1/index.ts", OpenCodeFixture.Replace(source, "host.integration.list(", "(host.integration as any).gone("));
        await using var broken = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-broken", Provider(endpoint, "application-key")));
        await using var person = OpenCodeFixture.Agent(client, directory, hooks: null);
        await using var hooked = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnToolExecuteAfter = (_, _) => default });

        await Assert.ThrowsAsync<Exception>(() => broken.RunAsync("Hello"));
        await person.RunAsync(Script.Of([Script.Write("person.txt")]));
        await hooked.RunAsync(Script.Of([Script.Write("hooked.txt")]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "person.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "hooked.txt")).IsEqualTo("written");
    }

    /// <summary>All copies of the bridge know all runs. A provider belongs only into the directory of its own.</summary>
    [Test]
    public async Task A_Provider_Should_Not_Appear_In_The_Directory_Of_Another_Run()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var elsewhere = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        var shown = new ConcurrentDictionary<string, string>(StringComparer.Ordinal);
        async Task ShowAsync(string where) => shown[where] = (await fixture.ShowAsync(where, "provider")).Single();
        await using var other = OpenCodeFixture.Agent(client, elsewhere, new OpenCodeHooks { OnToolExecuteBefore = async (_, _) => await ShowAsync(elsewhere) });
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, token) =>
            {
                await ShowAsync(directory);
                await other.RunAsync(Script.Of([Script.Write("other.txt")]), cancellationToken: token);
            },
        }, more: options => Use(options, "own-here", Provider(endpoint, "application-key")));

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(shown[directory]).Contains("own-here");
        await Assert.That(shown[elsewhere]).DoesNotContain("own-here");
    }

    /// <summary>The key is in the server's configuration, once as a key and once in a header.</summary>
    [Test]
    public async Task OnSessionModelRequest_Should_Not_See_A_Key_Of_The_Server()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await OpenCodeFixture.WriteAsync(directory, "opencode.json", Configuration("own-server", endpoint, header: "header-key"));
        var seen = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnSessionModelRequest = (request, _) =>
            {
                foreach (var header in request.Headers) { seen.Enqueue(header.Value); }
                return default;
            },
        }, more: options => options.Model = new ModelRef { ProviderId = "own-server", Id = "m" });

        await agent.RunAsync("Hello");

        await Assert.That(endpoint.Headers.Any(headers => headers["X-Secret"] == "header-key")).IsTrue();
        await Assert.That(string.Join(' ', seen)).DoesNotContain("server-key").And.DoesNotContain("header-key");
    }

    [Test]
    public async Task The_Server_Should_Never_Show_Or_Store_The_Address_And_The_Key()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var key = Guid.NewGuid().ToString("N");
        await using var endpoint = new ScriptedModel();
        var events = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        var listening = Task.Run(async () => await Assert.ThrowsAsync<Exception>(() => fixture.ListenAsync(events, stop.Token)), CancellationToken.None);
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-secret", Provider(endpoint, key)));
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]), session);
        // The run has ended, and its provider is gone. Somebody else who names it reaches nobody.
        await using var other = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => options.Model = new ModelRef { ProviderId = "own-secret", Id = "m" });
        var before = endpoint.Requests.Count;
        var refused = await Assert.ThrowsAsync<Exception>(() => other.RunAsync("Hello"));
        await Task.Run(stop.Cancel);
        await listening;

        await Assert.That(endpoint.Requests.Count).IsEqualTo(before);
        await Assert.That(refused?.Message).Contains("Model unavailable");
        var answers = await fixture.ShowAsync(directory, "config", "provider", "model", "integration", "credential", "plugin");
        var shown = string.Join('\n', events.Concat(answers).Append(await fixture.StoredAsync(session.SessionId!))); // The run has created the session.
        await Assert.That(shown).Contains("own-secret").And.DoesNotContain(key).And.DoesNotContain(endpoint.Address.Authority);
        await Assert.That(await fixture.FilesWithAsync(key)).IsEmpty();
    }

    /// <summary>When the endpoint refuses without a text, OpenCode writes the address into the error, and nothing else of what the application gave.</summary>
    [Test]
    public async Task A_Refused_Request_Should_Not_Show_Or_Store_The_Key()
    {
        using var client = fixture.Server.CreateClient();
        var key = Guid.NewGuid().ToString("N");
        await using var endpoint = new ScriptedModel { Refuses = true };
        var events = new ConcurrentQueue<string>();
        using var stop = new CancellationTokenSource();
        var listening = Task.Run(async () => await Assert.ThrowsAsync<Exception>(() => fixture.ListenAsync(events, stop.Token)), CancellationToken.None);
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, more: options => Use(options, "own-refused", Provider(endpoint, key)));
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var failure = await Assert.ThrowsAsync<Exception>(() => agent.RunAsync("Hello", session));
        await Task.Run(stop.Cancel);
        await listening;

        var shown = string.Join('\n', events.Append(await fixture.StoredAsync(session.SessionId!)).Append(failure?.Message)); // The run has created the session.
        await Assert.That(shown).Contains(endpoint.Address.Authority).And.DoesNotContain(key);
        await Assert.That(await fixture.FilesWithAsync(key)).IsEmpty();
    }

    /// <summary>The endpoint refuses only the first request. After a hook that fails, OpenCode goes its own way: it tries again.</summary>
    [Test]
    [Arguments("again", HttpStatusCode.BadRequest, 2)]
    [Arguments("stop", HttpStatusCode.ServiceUnavailable, 1)]
    [Arguments("fails", HttpStatusCode.ServiceUnavailable, 2)]
    public async Task OnSessionRetry_Should_Decide_Whether_OpenCode_Tries_Again(string decision, HttpStatusCode refusal, int requests)
    {
        using var client = fixture.Server.CreateClient();
        await using var endpoint = new ScriptedModel { Refuses = true, Refusal = refusal };
        using var logger = new RecordingLogger();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnSessionRetry = (retry, _) =>
            {
                endpoint.Refuses = false;
                if (decision == "fails") { throw new OpenCodeToolException("Nobody reads this."); }
                retry.Decision = decision == "stop" ? SessionRetryDecision.Stop : new SessionRetryDecision { Retry = true };
                return default;
            },
        }, more: options =>
        {
            Use(options, "own-retry", Provider(endpoint, "application-key"));
            options.Title = "A title would be one more request.";
        }, loggerFactory: logger);

        if (decision == "stop") { await Assert.ThrowsAsync<Exception>(() => agent.RunAsync("Hello")); }
        else { await Assert.That((await agent.RunAsync("Hello")).Text).IsEqualTo("done"); }

        await Assert.That(endpoint.Requests).Count().IsEqualTo(requests);
        await Assert.That(logger.Entries.Count(entry => entry.Message == "The hook 'session.retry' failed, so OpenCode went on as without it.")).IsEqualTo(decision == "fails" ? 1 : 0);
    }

    [Test]
    public async Task A_Run_With_Only_An_Endpoint_Should_Not_Free_The_Tools_That_An_Earlier_Crash_Left_Refused()
    {
        using var connection = new FaultyConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 }, GoneAfter = "answer" };
        using var client = FaultyConnection.Connect(connection, fixture.Server);
        using var healthy = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await using var crashed = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default });
        var session = (OpenCodeAgentSession)await crashed.CreateSessionAsync();
        await Assert.ThrowsAsync<Exception>(() => crashed.RunAsync(Script.Of([Script.Write("first.txt")], [Script.Write("second.txt")]), session));
        await OpenCodeFixture.WaitUntilIdleAsync(healthy, directory);

        await using var agent = OpenCodeFixture.Agent(healthy, directory, hooks: null, more: options => Use(options, "own-later", Provider(endpoint, "application-key")));
        var response = await agent.RunAsync(Script.Of([Script.Write("during.txt")]), await agent.CreateSessionAsync(session.SessionId!)); // The run has created it.
        await using var person = OpenCodeFixture.Agent(healthy, directory, hooks: null, more: options => options.Model = new ModelRef { ProviderId = "p", Id = "m" });
        await person.RunAsync(Script.Of([Script.Write("after.txt")]), await person.CreateSessionAsync(session.SessionId!)); // As above.

        await Assert.That(OpenCodeFixture.Results(response)).Contains("this was refused");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "during.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "after.txt")).IsNull();
    }

    [Test]
    public async Task Another_Models_List_Should_Wait_Until_The_Provider_Is_Free()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var endpoint = new ScriptedModel();
        await using var updated = OpenCodeFixture.Agent(client, directory, hooks: null, more: options => Use(options, "own-updated", Provider(endpoint, "new", new ConfigModel { ModelId = "second" })));
        Exception? during = null;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, token) => during = await Assert.ThrowsAsync<InvalidOperationException>(() => updated.RunAsync("Hello", cancellationToken: token)),
        }, more: options => Use(options, "own-updated", Provider(endpoint, "old", new ConfigModel { ModelId = "first" })));

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));
        await updated.RunAsync("Hello");

        await Assert.That(during?.Message).Contains("with another content");
        await Assert.That(endpoint.Requests.Last()).Contains("\"model\":\"second\"");
    }

    private static string Token(int number) => "Bearer token-" + number.ToString(CultureInfo.InvariantCulture);

    private static string HookTaken(string id) => $"The OpenCode server has a provider with the ID '{id}' in this directory already, so the application's own one cannot be used there. Nothing was sent. Give it another ID.";

    private static IEnumerable<string> Keys(ScriptedModel endpoint) => endpoint.Headers.Select(headers => headers["Authorization"] ?? "none").Distinct(StringComparer.Ordinal);

    private static string Configuration(string id, ScriptedModel endpoint, string more = "username", JsonNode? value = null, string package = "@opencode/ai/providers/openai-compatible", string header = "none") => new JsonObject
    {
        ["providers"] = new JsonObject
        {
            [id] = new JsonObject
            {
                ["package"] = package,
                ["headers"] = new JsonObject { ["X-Secret"] = header },
                ["settings"] = new JsonObject { ["baseURL"] = new Uri(endpoint.Address, "v1").AbsoluteUri, ["apiKey"] = "server-key" },
                ["models"] = new JsonObject { ["m"] = new JsonObject() },
            },
        },
        [more] = value ?? "somebody",
    }.ToJsonString();

    private static OpenCodeProvider Provider(ScriptedModel endpoint, string? key, ConfigModel? model = null, string package = "@opencode/ai/providers/openai-compatible", string? name = null, IReadOnlyDictionary<string, JsonElement>? body = null) => new()
    {
        Name = name,
        Body = body,
        Package = package,
        BaseUrl = new Uri(endpoint.Address, "v1"),
        ApiKey = key,
        Models = new Dictionary<string, ConfigModel>(StringComparer.Ordinal) { ["m"] = model ?? new() },
    };

    private static void Use(OpenCodeAgentOptions options, string id, OpenCodeProvider provider) =>
        (options.Providers, options.Model) = (new Dictionary<string, OpenCodeProvider>(StringComparer.Ordinal) { [id] = provider }, new ModelRef { ProviderId = id, Id = "m" });
}
