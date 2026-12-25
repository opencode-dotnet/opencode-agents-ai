using OpenCode.Sdk;

namespace OpenCode.Agents.AI.Bridge;

/// <summary>The calls of the bridge, the plugin in <c>opencode-plugin/index.ts</c>. Both files change together.</summary>
internal static class BridgeProtocol
{
    public const string Version = "1";

    /// <summary>The version is in the name, so applications with different versions of this package can share a server.</summary>
    public const string PluginId = "opencode-agents-ai-bridge-" + Version;

    /// <summary>The error of a call when no plugin answers it.</summary>
    public const string Unavailable = "rpc.unavailable";
    public const string ToolExecuteBefore = "tool.execute.before";
    public const string ToolExecuteAfter = "tool.execute.after";
    public const string PermissionEvaluate = "permission.evaluate";
    public const string SessionModelRequest = "session.model.request";
    public const string SessionPrompt = "session.prompt";
    public const string SessionContext = "session.context";
    public const string SessionRetry = "session.retry";
    public const string SessionIdle = "session.idle";
    public const string SessionStep = "session.step";

    private static readonly RpcDefinition Definition = new(PluginId);

    public static readonly RpcMethod<BridgeAsk, BridgeHello> Hello = Definition.Method("hello", BridgeJson.Default.BridgeAsk, BridgeJson.Default.BridgeHello);
    public static readonly RpcMethod<BridgeRegister, BridgeRegistered> Register = Definition.Method("register", BridgeJson.Default.BridgeRegister, BridgeJson.Default.BridgeRegistered);
    public static readonly RpcMethod<BridgeNext, BridgeDelivery> Next = Definition.Method("next", BridgeJson.Default.BridgeNext, BridgeJson.Default.BridgeDelivery);
    public static readonly RpcMethod<BridgeAnswer, BridgeEmpty> Answer = Definition.Method("answer", BridgeJson.Default.BridgeAnswer, BridgeJson.Default.BridgeEmpty);
    public static readonly RpcMethod<BridgeUnregister, BridgeEmpty> Unregister = Definition.Method("unregister", BridgeJson.Default.BridgeUnregister, BridgeJson.Default.BridgeEmpty);
}
