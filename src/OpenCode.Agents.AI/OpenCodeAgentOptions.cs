using Microsoft.Extensions.AI;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI;

/// <summary>
/// Configures the agent's OpenCode sessions, its tools and instructions, and the application's callbacks.
/// </summary>
public sealed class OpenCodeAgentOptions
{
    /// <summary>Gets or sets the model that every run uses, also in a continued session. Unset, the session keeps its model.</summary>
    public ModelRef? Model { get; set; }

    /// <summary>Gets or sets the application's own model endpoints by their provider ID, for this agent only. They need this package's bridge in the server.</summary>
    /// <remarks>
    /// Another session that names such a provider does not reach the endpoint. The run fails before the prompt when the server has a provider
    /// of that ID already, or when another run uses the same ID with other models or another package.
    /// </remarks>
    public IReadOnlyDictionary<string, OpenCodeProvider>? Providers { get; set; }

    /// <summary>Gets or sets agents of the application by their ID, for this agent's sessions only. They need this package's bridge in the server.</summary>
    /// <remarks>
    /// <see cref="Agent"/> selects one for the session, and the model can start one whose <c>Mode</c> is <c>Subagent</c> or <c>All</c>. The
    /// permission rules of the server's configuration hold for them too. While the run lasts, OpenCode's API shows them with all they have to
    /// everybody who uses the directory, so their <c>System</c> is no place for a secret.
    /// </remarks>
    public IReadOnlyDictionary<string, ConfigAgent>? Agents { get; set; }

    /// <summary>Gets or sets folders with skills on the application's machine, for this agent's sessions only. They need this package's bridge in the server.</summary>
    /// <remarks>
    /// A skill is a folder with a <c>SKILL.md</c>, also in a folder below, or another <c>.md</c> file at the top. The files beside a
    /// <c>SKILL.md</c> are there for the model only when the server runs on the same machine. A relative path starts at the application's
    /// working directory, which is often not the application's own folder.
    /// </remarks>
    public IReadOnlyList<string>? Skills { get; set; }

    /// <summary>Gets or sets the OpenCode agent profile that every run uses, also in a continued session. Unset, the session keeps its profile.</summary>
    public string? Agent { get; set; }

    /// <summary>Gets or sets the working directory, an absolute path on the server. Unset, the session keeps its directory.</summary>
    /// <remarks>
    /// A new session starts there. A run moves a continued session there only when the directory belongs to another project, which is
    /// another repository or no repository. In the same project the session stays where it is, also when that is another subdirectory
    /// or a worktree, because OpenCode's model can move its own session into a worktree. A move is permanent and takes the
    /// subagents in the session's directory along. When the session is busy, the run waits for the end of that work first.
    /// </remarks>
    public string? Directory { get; set; }

    /// <summary>Gets or sets the permission rules that every run uses, also in a continued session.</summary>
    /// <remarks>
    /// The last rule that matches decides. A run puts these rules after the ones that the session has, so they win over them, and
    /// keeps the others. They stay in the session. A subagent that started before a rule was added does not have it.
    /// </remarks>
    public IReadOnlyList<PermissionRule>? Permissions { get; set; }

    /// <summary>Gets or sets the title of a new OpenCode session.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets the application's own functions that the agent can call. The agent reads the list when it is created.</summary>
    /// <remarks>
    /// A function wrapped in <see cref="ApprovalRequiredAIFunction"/> asks through <see cref="OnPermissionRequest"/> before it
    /// runs. A rule in <see cref="Permissions"/> that denies the function, or that names it, takes precedence; the agent logs a
    /// warning when such a rule lets the function run without asking. OpenCode remembers the reply
    /// <c>always</c> and does not ask again for that function in the same session.
    /// </remarks>
    public IReadOnlyList<AIFunction>? Tools { get; set; }

    /// <summary>Gets or sets the MCP servers that every run makes available in the session's directory, by name.</summary>
    /// <remarks>
    /// OpenCode starts and connects them, on its own machine. They belong to the directory, not to the session: every session in
    /// that directory can use them, a server with the same name is replaced, and they stay until OpenCode restarts. A run waits
    /// while a new server starts. When one cannot start, the run goes on without its tools and the agent logs a warning. The tools
    /// run without asking unless a rule in <see cref="Permissions"/> or in the OpenCode configuration says otherwise.
    /// </remarks>
    public IReadOnlyDictionary<string, IMcpServerConfig>? McpServers { get; set; }

    /// <summary>Gets or sets whether <see cref="McpServers"/> are only for the run's session and its subagents. The default is false. It needs this package's bridge in the server, as <see cref="Hooks"/> do.</summary>
    /// <remarks>
    /// OpenCode then starts them for the run and stops them at its end. The run fails when the directory has a server with that name already, or one
    /// whose tools have names that begin in the same way. OpenCode does not ask before such a server is used, also where a rule of its configuration says
    /// that it should; a rule with <see cref="PermissionEffect.Ask"/> in <see cref="Permissions"/> brings the question back. The prompts of a server are commands in OpenCode, and everybody in the directory can use these during the run.
    /// OpenCode keeps a sign-in for all sessions, so it is switched off for a server that sets neither <c>OAuth</c> nor <c>Identity</c>. Give each user's token in <c>Headers</c>.
    /// </remarks>
    public bool McpServersPerSession { get; set; }

    /// <summary>Gets or sets the instructions that OpenCode adds to the system prompt.</summary>
    public string? Instructions { get; set; }

    /// <summary>Gets or sets the callback that answers an OpenCode permission request.</summary>
    /// <remarks>
    /// For a function in <see cref="Tools"/>, <see cref="PermissionRequest.Action"/> is the function's own name. When something else in OpenCode
    /// has that name, for example its tool <c>edit</c>, the agent refuses its requests without asking, and logs a warning.
    /// </remarks>
    public Func<PermissionRequest, CancellationToken, ValueTask<SessionPermissionReplyRequest>>? OnPermissionRequest { get; set; }

    /// <summary>Gets or sets the hooks that OpenCode runs while the agent works. They need this package's bridge in the server.</summary>
    /// <remarks>
    /// A server that the application starts gets it with <see cref="OpenCodeServerOptionsExtensions.AddAgentBridge"/>, and one that runs
    /// already with <see cref="InstallBridge"/>. Without it, a run with hooks fails before the prompt.
    /// </remarks>
    public OpenCodeHooks? Hooks { get; set; }

    /// <summary>Gets or sets whether a run with <see cref="Hooks"/> may install this package's bridge in a server that runs already. The default is false.</summary>
    /// <remarks>
    /// When the bridge does not answer, the run writes it into <c>.opencode/plugins</c> of the session's directory, on the server's machine.
    /// OpenCode then loads it for every session in that directory. The folder stays there, and git ignores it. When the
    /// session is moved to a directory without the bridge, the run ends with an error.
    /// </remarks>
    public bool InstallBridge { get; set; }

    /// <summary>Gets or sets the callback that answers a form: a question of the agent, or another request for input.</summary>
    /// <remarks>
    /// Return null when nobody answers; the run then goes on. Without a callback, a question is cancelled and the run goes on, any other
    /// form of the session fails the run, and a form of an MCP server waits for another client. When OpenCode asks whether it may search the
    /// web, only that search is cancelled, with a warning in the log. OpenCode checks the answer, and the run fails when it is refused.
    /// OpenCode does not fill in the default of a field. A form of an MCP server belongs to no session. The callback gets it while this run calls a tool of that
    /// server or runs a script in the form's directory; another run that does the same at that moment gets it too.
    /// </remarks>
    public Func<FormInfo, CancellationToken, ValueTask<SessionFormReplyRequest?>>? OnFormRequest { get; set; }
}
