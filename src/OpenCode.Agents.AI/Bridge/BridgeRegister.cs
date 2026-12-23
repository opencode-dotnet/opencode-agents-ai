namespace OpenCode.Agents.AI.Bridge;

/// <param name="Registration">The run chooses the ID, so it can release a registration whose answer it never got.</param>
/// <param name="Session">The run's session.</param>
/// <param name="Hooks">The names of the hooks that the application has set.</param>
/// <param name="Providers">The application's providers by their ID.</param>
internal sealed record BridgeRegister(string Registration, string Session, IReadOnlyList<string> Hooks, IReadOnlyDictionary<string, BridgeProvider>? Providers);
