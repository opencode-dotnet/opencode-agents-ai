using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.ServerTests.Support;

/// <summary>An MCP server with one of everything that a session can get. OpenCode's own program runs it, so nothing has to be installed.</summary>
internal static class McpProgram
{
    private const string Source = """
        const [, , name, tool] = process.argv
        const skill = `---\nname: guide\ndescription: SKILL-OF-${name}\n---\nGUIDE-OF-${name}`
        const uri = "skill://guide/SKILL.md"
        const file = { uri, size: skill.length, digest: "sha256:" + require("crypto").createHash("sha256").update(skill).digest("hex") }
        const extensions = { "io.modelcontextprotocol/skills": {} }
        const answers = {
          initialize: ({ protocolVersion }) => ({ protocolVersion, capabilities: { tools: {}, resources: {}, extensions }, instructions: `INSTRUCTIONS-OF-${name}`, serverInfo: { name, version: "1" } }),
          "tools/list": () => ({ tools: [{ name: tool, description: `TOOL-OF-${name}`, inputSchema: { type: "object", properties: {} } }] }),
          "tools/call": () => ({ content: [{ type: "text", text: `PONG-OF-${name}` }] }),
          "resources/list": () => ({ resources: [{ uri: "doc://one", name: `RESOURCE-OF-${name}` }] }),
          "resources/templates/list": () => ({ resourceTemplates: [{ uriTemplate: "doc://{id}", name: `TEMPLATE-OF-${name}` }] }),
          "resources/read": (params) => ({ contents: [{ uri: params.uri, mimeType: "text/plain", text: params.uri === uri ? skill : `SECRET-OF-${name}` }] }),
          "skills/list": () => ({ skills: [{ uri, frontmatter: { name: "guide", description: `SKILL-OF-${name}` }, resources: [file] }] }),
        }
        process.stdin.on("close", () => setTimeout(() => {}, 1000)) // It needs a moment to end.
        require("readline").createInterface({ input: process.stdin }).on("line", (line) => {
          const { id, method, params } = JSON.parse(line)
          if (id !== undefined) process.stdout.write(JSON.stringify({ jsonrpc: "2.0", id, result: answers[method]?.(params) ?? {} }) + "\n")
        })
        """;

    /// <summary>All that a session can ask of the server <c>shop</c>.</summary>
    public static readonly Step[] Everything =
        [new("shop_ping", new { }), new("opencode_list_mcp_resources", new { }), new("opencode_read_mcp_resource", new { server = "shop", uri = "doc://one" }), new("skill", new { id = "shop:guide" })];

    /// <summary>The configuration of a server in a directory. All that comes from it ends with <c>-OF-</c> and the name.</summary>
    public static async Task<McpLocalConfig> WriteAsync(OpenCodeFixture fixture, string directory, string name, string tool = "ping")
    {
        await OpenCodeFixture.WriteAsync(directory, "mcp.cjs", Source);
        return new() { Command = [fixture.Program, OpenCodeFixture.FileSystem.Path.Combine(directory, "mcp.cjs"), name, tool], Environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["BUN_BE_BUN"] = "1" } };
    }
}
