using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenCode.Agents.AI.Answers;

[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
internal sealed partial class AnswerJson : JsonSerializerContext;
