using System.Globalization;
using Microsoft.Extensions.AI;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Tests.Allocations;

/// <summary>What one turn allocates, with the SDK and Microsoft's library. The recorded bytes are in <c>allocation-baseline.txt</c>: runtime, turn, bytes, and the tolerance in percent.</summary>
[NotInParallel] // The bytes are those of the whole process.
public sealed class AllocationTests
{
#if NET472
    private const string Runtime = ".NET Framework 4.7.2";
#elif NET11_0_OR_GREATER
    private const string Runtime = ".NET 11.0";
#else
    private const string Runtime = ".NET 10.0";
#endif

    [Test]
    [Arguments("plain", 0)]
    [Arguments("tool", 0)]
    [Arguments("long", 300)]
    public async Task A_Turn_Should_Allocate_What_Is_Recorded(string turn, int pieces)
    {
        using var server = new RecordedServer(await ReadAsync(turn == "tool" ? "turn-tool.txt" : "turn-plain.txt"), (pieces, new string('x', 50)));
        using var client = new OpenCodeClient(new OpenCodeClientOptions { Endpoint = new Uri("http://localhost"), Password = "x", HttpHandler = server });
#pragma warning disable OPENCODE001 // The SDK marks its client-hosted tools as experimental.
        await using var agent = new OpenCodeAgent(client, new OpenCodeAgentOptions { Directory = "/work", Tools = turn == "tool" ? [AIFunctionFactory.Create((string city) => city, "get_weather")] : null }) { ConnectTools = _ => server, PreviousRunLimit = TimeSpan.Zero };
#pragma warning restore OPENCODE001
        var line = (await ReadAsync("AllocationBaseline.txt")).Split('\n').Single(line => line.StartsWith($"{Runtime}\t{turn}\t", StringComparison.Ordinal)).Split('\t');
        var (recorded, tolerance) = (double.Parse(line[2], CultureInfo.InvariantCulture), double.Parse(line[3], CultureInfo.InvariantCulture));

        await MeasureAsync(pieces == 0 ? 400 : 60); // The runtime compiles the code a second time after some calls.
        var measured = new List<double>();
        for (var batch = 0; batch < 5; batch++) { measured.Add(await MeasureAsync(pieces == 0 ? 40 : 8)); }
        measured.Sort();

        await Assert.That(Math.Abs(measured[2] - recorded)).IsLessThanOrEqualTo(recorded * tolerance / 100)
            .Because($"the turn '{turn}' allocates {((long)measured[2]).ToString(CultureInfo.InvariantCulture)} bytes on {Runtime}, and {line[2]} are recorded. Remove what is new, or record the number and give the reason in the pull request");

        async Task<double> MeasureAsync(int turns)
        {
            var before = Allocated();
            for (var i = 0; i < turns; i++)
            {
                await foreach (var _ in agent.RunStreamingAsync("Hello")) { server.Take(); }
            }

            return (Allocated() - before) / (double)turns;
        }
    }

    private static async Task<string> ReadAsync(string file)
    {
        using var reader = new StreamReader(typeof(AllocationTests).Assembly.GetManifestResourceStream("Fixtures." + file)!); // The project embeds it.
        return await reader.ReadToEndAsync();
    }

    private static long Allocated()
    {
#if NET472
        AppDomain.MonitoringIsEnabled = true;
        return AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
#else
        return GC.GetTotalAllocatedBytes(precise: true);
#endif
    }
}
