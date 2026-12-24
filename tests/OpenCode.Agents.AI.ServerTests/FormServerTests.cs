using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What OpenCode and its MCP servers ask the user.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class FormServerTests(OpenCodeFixture fixture)
{
    /// <summary>Nobody has ever chosen a search provider on this server, so OpenCode asks before it searches. The form is cancelled, so no search leaves the machine.</summary>
    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task A_Run_Should_Go_On_Without_A_Web_Search_That_Nobody_Allowed(bool subagent)
    {
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        var query = Guid.NewGuid().ToString("N");
        var search = new Step("websearch", new { query });
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, loggerFactory: logger);

        var response = await agent.RunAsync(Script.Of([subagent ? Script.Subagent([search]) : search]));

        await Assert.That(response.Text).EndsWith("done");
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains(query, StringComparison.Ordinal) && request.Contains("Web search cancelled", StringComparison.Ordinal))).IsTrue();
        var (level, message) = logger.Entries.Single();
        await Assert.That(level).IsEqualTo(LogLevel.Warning);
        await Assert.That(message).Contains("\"websearch\": { \"provider\": \"random\" }").And.Contains("OnFormRequest");
    }

    /// <summary>The user's own session calls the server <c>shop</c>, which asks. The run in the same directory works with the server <c>shop_eu</c>, so the question is not its own.</summary>
    [Test]
    [Arguments("a tool")]
    [Arguments("a script")]
    public async Task A_Run_Should_Not_Get_A_Question_Of_The_Users_Other_Work(string running)
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        var directory = fixture.NewDirectory();
        var seen = new ConcurrentQueue<string>();
        using var asked = new SemaphoreSlim(0);
        await using var agent = await ShopsAsync(client, directory, codeMode: running == "a script", (form, _) =>
        {
            seen.Enqueue(form.Title ?? "");
            asked.Release();
            return new((SessionFormReplyRequest?)null);
        });
        await using var user = OpenCodeFixture.Agent(client, directory, hooks: null);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var run = Task.Run(() => agent.RunAsync(Script.Of([running == "a script" ? new Step("execute", new { code = "return await tools.shop_eu.wait({})" }) : new Step("shop_eu_wait", new { })]), session), CancellationToken.None);
        await OpenCodeFixture.WaitForFileAsync(directory, "waiting.txt");

        var other = Task.Run(async () => await Assert.ThrowsAsync<OperationCanceledException>(() => user.RunAsync(Script.Of([new Step("shop_order", new { })]), cancellationToken: stop.Token)), CancellationToken.None);
        var location = new LocationSelector { Directory = directory };
        while ((await client.Forms.ListFormsAsync(new FormListRequest { Location = location })).Forms.Count == 0) { await Task.Yield(); }
        // The run looks at one question after the other, so it has decided about the shop's when it gets this one.
        await client.Sessions.GetSessionClient(session.SessionId!).CreateFormAsync(new SessionFormCreateRequest { Title = "its own", Fields = [new FormStringField { Key = "a" }] }); // The run has created the session.
        await Assert.That(await asked.WaitAsync(OpenCodeFixture.HangGuard)).IsTrue();
        await OpenCodeFixture.WriteAsync(directory, "go.txt", "");
        await run;
        await Task.Run(stop.Cancel);
        await other;

        await Assert.That(seen).IsEquivalentTo(["its own"]);
    }

    /// <summary>OpenCode names a script's call in another way than a tool, and tells it a moment later.</summary>
    [Test]
    public async Task A_Run_Should_Get_The_Question_Of_The_Server_That_Its_Script_Calls()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var agent = await ShopsAsync(client, directory, codeMode: true, (_, _) =>
            new(new SessionFormReplyRequest { Answer = new Dictionary<string, FormValue>(StringComparer.Ordinal) { ["count"] = FormValue.FromNumber(3) } }));

        var response = await agent.RunAsync(Script.Of([new Step("execute", new { code = "return await tools.shop.order({})" })]));

        await Assert.That(OpenCodeFixture.Results(response)).Contains("ordered").And.Contains("3");
    }

    /// <summary>An agent with two MCP servers. Their tool <c>order</c> asks how many, and <c>wait</c> waits for a file. OpenCode's own program runs them, so nothing has to be installed.</summary>
    private async Task<OpenCodeAgent> ShopsAsync(OpenCodeClient client, string directory, bool codeMode, Func<FormInfo, CancellationToken, ValueTask<SessionFormReplyRequest?>> onFormRequest)
    {
        const string script = """
            const fs = require("fs")
            const send = (message) => process.stdout.write(JSON.stringify({ jsonrpc: "2.0", ...message }) + "\n")
            const tool = (name) => ({ name, description: name, inputSchema: { type: "object", properties: {} } })
            const say = (id, text) => send({ id, result: { content: [{ type: "text", text }] } })
            let call
            require("readline").createInterface({ input: process.stdin }).on("line", (line) => {
              const { id, method, params, result } = JSON.parse(line)
              if (method === "initialize") send({ id, result: { protocolVersion: params.protocolVersion, capabilities: { tools: {} }, serverInfo: { name: "shop", version: "1" } } })
              else if (method === "tools/list") send({ id, result: { tools: [tool("order"), tool("wait")] } })
              else if (method === "tools/call" && params.name === "wait") {
                fs.writeFileSync("waiting.txt", "")
                const timer = setInterval(() => { if (fs.existsSync("go.txt")) { clearInterval(timer); say(id, "waited") } }, 20)
              }
              else if (method === "tools/call") { call = id; send({ id: "ask", method: "elicitation/create", params: { message: "How many?", requestedSchema: { type: "object", properties: { count: { type: "integer", title: "Count" } }, required: ["count"] } } }) }
              else if (id === "ask") say(call, "ordered " + JSON.stringify(result))
              else if (id !== undefined) send({ id, result: {} })
            })
            """;
        await OpenCodeFixture.WriteAsync(directory, "shop.cjs", script);
        var shop = new McpLocalConfig { Command = [fixture.Program, OpenCodeFixture.FileSystem.Path.Combine(directory, "shop.cjs")], Cwd = directory, Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["BUN_BE_BUN"] = "1" } };
        return OpenCodeFixture.Agent(client, directory, hooks: null, codeMode, options =>
        {
            options.McpServers = new Dictionary<string, IMcpServerConfig>(StringComparer.Ordinal) { ["shop"] = shop, ["shop_eu"] = shop };
            options.OnFormRequest = onFormRequest;
        });
    }
}
