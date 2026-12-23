namespace OpenCode.Agents.AI.Bridge;

/// <summary>A skill of the application, as its file is. The bridge reads the front matter, so this package needs no library for YAML.</summary>
/// <param name="Path">The file on the application's machine. The server uses the path only when it has the same file there.</param>
/// <param name="Text">The whole file.</param>
internal sealed record BridgeSkill(string Path, string Text)
{
    /// <summary>As deep as OpenCode looks for skills below a folder.</summary>
    private const int Depth = 6;
    private const string Manifest = "SKILL.md";

    /// <summary>OpenCode looks into none of these, and into nothing that begins with a dot.</summary>
    private static readonly HashSet<string> Ignored = [with(StringComparer.Ordinal), "node_modules", "venv", "__pycache__"];

    /// <summary>Reads the skills of the application's folders by their ID, as OpenCode does for the folders in its configuration.</summary>
    /// <exception cref="InvalidOperationException">A folder does not exist or has no skill, or two skills have the same ID.</exception>
    public static async Task<IReadOnlyDictionary<string, BridgeSkill>> ReadAllAsync(IReadOnlyList<string> folders, CancellationToken cancellationToken)
    {
        var skills = new Dictionary<string, BridgeSkill>(StringComparer.Ordinal);
        foreach (var folder in folders)
        {
            if (!Directory.Exists(folder)) { throw new InvalidOperationException($"The folder of skills '{folder}' does not exist on the application's machine. An address of the web belongs into 'skills' in OpenCode's configuration."); }
            var root = System.IO.Path.GetFullPath(folder);
            var files = Find(root, Depth).ToArray();
            if (files.Length == 0) { throw new InvalidOperationException($"The folder '{folder}' has no skill: no {Manifest} in it or in a folder below, and no other .md file at its top."); }
            foreach (var file in files)
            {
                var id = System.IO.Path.GetFileName(file) == Manifest
                    ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file)!) // A file has a folder.
                    : System.IO.Path.GetFileNameWithoutExtension(file);
                if (skills.TryGetValue(id, out var other)) { throw new InvalidOperationException($"Two skills have the ID '{id}': '{other.Path}' and '{file}'."); }
                skills.Add(id, new BridgeSkill(file, await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false)));
            }
        }

        return skills;
    }

    private static IEnumerable<string> Find(string folder, int depth)
    {
        var files = Directory.EnumerateFiles(folder, "*.md").Where(file => System.IO.Path.GetFileName(file) is not ['.', ..] && file.EndsWith(".md", StringComparison.Ordinal)).ToArray();
        // A skill's folder is its own; what is below it belongs to the skill.
        if (Array.Find(files, file => System.IO.Path.GetFileName(file) == Manifest) is { } manifest) { return [manifest]; }
        var below = depth == 0
            ? []
            : Directory.EnumerateDirectories(folder)
                .Where(child => System.IO.Path.GetFileName(child) is var name && name is not ['.', ..] && !Ignored.Contains(name))
                .SelectMany(child => Find(child, depth - 1));
        return [.. depth == Depth ? files : [], .. below];
    }
}
