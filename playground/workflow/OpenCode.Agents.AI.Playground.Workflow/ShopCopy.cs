namespace OpenCode.Agents.AI.Playground.Workflow;

/// <summary>A copy of the shop with one bug, in a folder of its own. The agents work only there.</summary>
internal sealed class ShopCopy : IDisposable
{
    private readonly string _changed;
    private readonly ILogger _logger;
    private string _before = "";

    private ShopCopy(string file, ILogger logger) => (_changed, _logger) = (Path.Combine(Folder, file), logger);

    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "opencode-shop-" + Guid.NewGuid().ToString("N"));

    public static async Task<ShopCopy> CreateAsync(Bug bug, ILogger logger, CancellationToken token)
    {
        var copy = new ShopCopy(bug.File, logger);
        Directory.CreateDirectory(copy.Folder);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(AppContext.BaseDirectory, "shop"))) { File.Copy(file, Path.Combine(copy.Folder, Path.GetFileName(file))); }
        copy._before = bug.Planted.Aggregate(await File.ReadAllTextAsync(copy._changed, token), (code, planted) => code.Replace(planted.Right, planted.Wrong, StringComparison.Ordinal));
        await File.WriteAllTextAsync(copy._changed, copy._before, token);
        return copy;
    }

    /// <summary>The lines that are gone and those that are new. Enough for a file of twenty lines.</summary>
    public async Task<IReadOnlyList<string>> DiffAsync(CancellationToken token)
    {
        var (before, after) = (_before.Split('\n'), (await File.ReadAllTextAsync(_changed, token)).Split('\n'));
        return [.. before.Except(after, StringComparer.Ordinal).Select(line => "- " + line.Trim()), .. after.Except(before, StringComparer.Ordinal).Select(line => "+ " + line.Trim())];
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Something still has a file open, for example the tests of a run that was stopped.
            _logger.ShopStays(error, Folder);
        }
    }
}
