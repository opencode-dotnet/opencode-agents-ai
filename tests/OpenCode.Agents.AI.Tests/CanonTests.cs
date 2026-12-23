using System.Reflection;
using System.Text.Json;
using Microsoft.Agents.AI;
using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Tests;

/// <summary>Facts in the architecture pages that no compiler checks and that a version update makes wrong.</summary>
public sealed class CanonTests
{
    /// <summary>A new SDK version can bring a new OpenCode release, and the behaviour copied from it has to be checked again.</summary>
    [Test]
    public async Task Agent_Integration_Should_Name_The_Sdk_Version_That_Its_Copied_Behaviour_Was_Checked_Against() =>
        await Assert.That(await ReadAsync("AgentIntegration.md"))
            .Contains($"Checked against OpenCodeDotNet.Sdk {VersionOf<OpenCodeClient>()}, which is built for OpenCode ", StringComparison.Ordinal);

    /// <summary>Otherwise the server tests and the package's consumers go on with the old release, and stay green when the new one breaks a hook.</summary>
    [Test]
    public async Task The_Server_Tests_Should_Use_The_OpenCode_Release_That_The_Sdk_Is_Built_For()
    {
        using var package = JsonDocument.Parse(await ReadAsync("ServerTests.json"));
        var releases = package.RootElement.GetProperty("optionalDependencies").EnumerateObject().Select(platform => platform.Value.GetString()).Distinct(StringComparer.Ordinal);

        await Assert.That(await ReadAsync("AgentIntegration.md")).Contains($"which is built for OpenCode {releases.Single()}.", StringComparison.Ordinal);
    }

    /// <summary>A new MAF version can bring Microsoft's provider a feature that the table does not have yet.</summary>
    [Test]
    public async Task Feature_Parity_Should_Name_The_Maf_Version() =>
        await Assert.That(await ReadAsync("FeatureParity.md")).Contains($"MAF {VersionOf<AIAgent>()})", StringComparison.Ordinal);

    [Test]
    public async Task Feature_Parity_Should_Give_Each_Row_A_State_And_Name_Tests_That_Exist()
    {
        var tests = typeof(CanonTests).Assembly.GetTypes().SelectMany(type => type.GetMethods().Select(method => method.Name).Append(type.Name)).ToHashSet(StringComparer.Ordinal);
        var rows = (await ReadAsync("FeatureParity.md")).Split('\n').Where(line => line.StartsWith("| ", StringComparison.Ordinal) && char.IsDigit(line[2])).ToArray();

        await Assert.That(rows).IsNotEmpty();
        foreach (var row in rows)
        {
            var cells = row.Split('|').Select(cell => cell.Trim()).ToArray(); // An empty one, number, feature, state, proof, an empty one.
            var named = cells[4].Split('`').Where(name => name.Contains("_Should_", StringComparison.Ordinal) || name.EndsWith("Tests", StringComparison.Ordinal)).ToArray();
            await Assert.That(cells.Length).IsEqualTo(6).Because(row);
            await Assert.That(cells[3]).Matches(@"^(Proven|Planned|Partly: .+|Dropped \d{4}-\d{2}-\d{2}: .+)$").Because(row);
            await Assert.That(named.Where(name => !tests.Contains(name))).IsEmpty().Because(row);
            if (cells[3] == "Proven") { await Assert.That(named).IsNotEmpty().Because(row); }
        }
    }

    private static string VersionOf<T>() =>
        typeof(T).Assembly.GetCustomAttributes<AssemblyInformationalVersionAttribute>().Single().InformationalVersion.Split('+')[0];

    private static async Task<string> ReadAsync(string file)
    {
        using var stream = typeof(CanonTests).Assembly.GetManifestResourceStream("Fixtures." + file)
            ?? throw new InvalidOperationException($"The file {file} was not embedded.");
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }
}
