using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCode.Agents.AI.Bridge;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(BridgeEmpty))]
[JsonSerializable(typeof(BridgeRegister))]
[JsonSerializable(typeof(BridgeNext))]
[JsonSerializable(typeof(BridgeDelivery))]
[JsonSerializable(typeof(BridgeAnswer))]
[JsonSerializable(typeof(BridgeUnregister))]
[JsonSerializable(typeof(BridgeToolCall))]
[JsonSerializable(typeof(BridgePermission))]
[JsonSerializable(typeof(BridgeModelRequest))]
[JsonSerializable(typeof(BridgePrompt))]
[JsonSerializable(typeof(BridgeContext))]
[JsonSerializable(typeof(BridgeRetry))]
[JsonSerializable(typeof(BridgeIdle))]
[JsonSerializable(typeof(BridgeStep))]
[JsonSerializable(typeof(BridgeHello))]
[JsonSerializable(typeof(BridgeAsk))]
[JsonSerializable(typeof(BridgeRegistered))]
internal sealed partial class BridgeJson : JsonSerializerContext;
