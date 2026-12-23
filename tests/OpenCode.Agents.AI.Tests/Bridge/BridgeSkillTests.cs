using OpenCode.Agents.AI.Bridge;
using Testably.Abstractions;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class BridgeSkillTests : IDisposable
{
    private static readonly RealFileSystem FileSystem = new();
    private readonly string _root = FileSystem.Path.Combine(FileSystem.Path.GetTempPath(), "opencode-agents-ai-skills-" + Guid.NewGuid().ToString("N"));

    public BridgeSkillTests() => FileSystem.Directory.CreateDirectory(_root);

    public void Dispose() => FileSystem.Directory.Delete(_root, recursive: true);

    [Test]
    public async Task ReadAllAsync_Should_Find_The_Files_That_OpenCode_Takes_For_Skills()
    {
        // At the top.
        await WriteAsync("top.md");
        await WriteAsync(".dot.md");
        await WriteAsync("other.txt");
        // Below.
        await WriteAsync("a/SKILL.md");
        await WriteAsync("a/reference.md");
        await WriteAsync("a/inner/SKILL.md");
        await WriteAsync("b/no-skill.md");
        await WriteAsync("1/2/3/4/5/deepest/SKILL.md");
        await WriteAsync("1/2/3/4/5/6/too-deep/SKILL.md");
        foreach (var folder in new[] { ".hidden", "node_modules", "venv", "__pycache__" }) { await WriteAsync(folder + "/x/SKILL.md"); }

        var skills = await BridgeSkill.ReadAllAsync([_root], CancellationToken.None);

        await Assert.That(skills.Keys).IsEquivalentTo(["top", "a", "deepest"]);
        await Assert.That(skills["a"]).IsEqualTo(new BridgeSkill(FileSystem.Path.Combine(_root, "a", "SKILL.md"), "text of a/SKILL.md"));
    }

    /// <summary>A folder in the options can also be the skill itself.</summary>
    [Test]
    public async Task ReadAllAsync_Should_Take_A_Folder_With_A_Manifest_As_One_Skill()
    {
        await WriteAsync("single/SKILL.md");
        await WriteAsync("single/notes.md");

        await Assert.That((await BridgeSkill.ReadAllAsync([FileSystem.Path.Combine(_root, "single")], CancellationToken.None)).Keys).IsEquivalentTo(["single"]);
        await Assert.That((await BridgeSkill.ReadAllAsync([FileSystem.Path.Combine(_root, "single") + FileSystem.Path.DirectorySeparatorChar], CancellationToken.None)).Keys).IsEquivalentTo(["single"]);
    }

    [Test]
    [Arguments("missing", "The folder of skills '@' does not exist on the application's machine.")]
    [Arguments("empty", "The folder '@' has no skill: ")]
    [Arguments("twice", "Two skills have the ID 'same': ")]
    public async Task ReadAllAsync_Should_Refuse_Folders_That_Cannot_Be_Meant(string name, string expected)
    {
        await WriteAsync("empty/text.txt");
        await WriteAsync("twice/same.md");
        await WriteAsync("twice/below/same/SKILL.md");
        var folder = FileSystem.Path.Combine(_root, name);

        ArgumentNullException.ThrowIfNull(expected);
        await Assert.That(async () => await BridgeSkill.ReadAllAsync([folder], CancellationToken.None)).Throws<InvalidOperationException>()
            .WithMessageContaining(string.Join(folder, expected.Split('@')), StringComparison.Ordinal);
    }

    private async Task WriteAsync(string name)
    {
        var path = FileSystem.Path.Combine(_root, name);
        FileSystem.Directory.CreateDirectory(FileSystem.Path.GetDirectoryName(path)!); // The path has a directory.
        using var writer = new StreamWriter(FileSystem.File.Create(path));
        await writer.WriteAsync("text of " + name);
    }
}
