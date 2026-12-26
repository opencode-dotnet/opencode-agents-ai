using System.Text.Json;

namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>A prompt that tells <see cref="ScriptedModel"/> what to do: in each turn some parallel tool calls, and then a last text.</summary>
internal static class Script
{
    public const string Mark = "SCRIPT ";

    public static string Of(params Step[][] turns) => Mark + JsonSerializer.Serialize(turns);

    /// <summary>The model's provider refuses the request, and the turn fails.</summary>
    public static readonly Step Failure = new("no answer", new { });

    /// <summary>The model never answers.</summary>
    public static readonly Step Silence = new("silence", new { });

    public static Step Write(string path, string content = "written") => new("write", new { path, content });

    public static Step Read(string path) => new("read", new { path });

    public static Step BackgroundShell(string command) => new("shell", new { command, background = true });

    public static Step Code(string code) => new("execute", new { code });

    public static Step Subagent(params Step[][] turns) => new("subagent", new { agent = "general", description = "a part", prompt = Of(turns) });
}
