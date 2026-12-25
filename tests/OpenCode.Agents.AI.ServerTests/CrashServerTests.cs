using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>A plain server that is started again after a crash never goes on with its work, and lists it as running for ever.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class CrashServerTests(OpenCodeFixture fixture)
{
    [Test]
    public async Task A_Run_Should_End_When_Its_Subagent_Died_With_The_Server()
    {
        await using var server = await fixture.StartAnotherAsync();
        using var connection = new MovingConnection { InnerHandler = new HttpClientHandler { MaxConnectionsPerServer = 100 }, Server = server };
        using var client = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = server.Endpoint, HttpHandler = connection });
        using var logger = new RecordingLogger();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks: null, loggerFactory: logger);
        var run = Task.Run(() => agent.RunAsync(Script.Of([Script.Subagent([Script.Silence])])));
        // Now the run waits only for events. A crash during one of its requests ends it with that request's error (issue 51).
        for (var clock = Stopwatch.StartNew(); fixture.SilentRequests == 0 || connection.JobLists == 0; await Task.Yield())
        {
            if (clock.Elapsed > OpenCodeFixture.HangGuard) { throw new TimeoutException("The run never waited for its subagent."); }
        }

        using (var process = Process.GetProcessById(server.ProcessId)) { process.Kill(); }
        await using var next = await fixture.StartAnotherAsync();
        connection.Server = next;

        await Assert.That((await run.WaitAsync(OpenCodeFixture.HangGuard)).Text).IsEqualTo("done");
        await Assert.That(logger.Entries.Single().Message).Contains("does not go on with the subagent");
    }

    /// <summary>Leads to the server of the moment, like a fixed address.</summary>
    private sealed class MovingConnection : DelegatingHandler
    {
        private volatile int _jobLists;

        public required OpenCodeServer Server { get; set; }

        /// <summary>How often the run has read which of its jobs are left.</summary>
        public int JobLists => _jobLists;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri(Server.Endpoint, request.RequestUri!.PathAndQuery); // The SDK's requests have one.
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Server.Username}:{Server.Password}")));
            var response = await base.SendAsync(request, cancellationToken);
            if (request.RequestUri.AbsolutePath.EndsWith("/job", StringComparison.Ordinal))
            {
                _ = await response.Content.ReadAsStringAsync(cancellationToken); // Not only the head of the answer.
                _jobLists++;
            }

            return response;
        }
    }
}
