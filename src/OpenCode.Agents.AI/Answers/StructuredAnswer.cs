using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Answers;

/// <summary>
/// The answer of one run in the form that its caller asked for. The model gives it by calling this function, as OpenCode does it for the agents
/// that a script starts with a schema.
/// </summary>
internal sealed class StructuredAnswer : AIFunction
{
    private const string DefaultName = "structured_output";
    private const int MostProblems = 5;
    private const int MostText = 200;

    private readonly AnswerSchema _schema;
    private readonly HashSet<string> _calls = [with(StringComparer.Ordinal)];
    private readonly StringBuilder _text = new();

    /// <param name="format">The form. Without a schema the answer is any object.</param>
    /// <param name="tools">The application's functions. One of them can have the usual name already.</param>
    /// <exception cref="InvalidOperationException">The schema has something that this package cannot check.</exception>
    public StructuredAnswer(ChatResponseFormatJson format, AgentTools tools)
    {
        _schema = new AnswerSchema(format.Schema ?? JsonElement.Parse("""{"type":"object"}"""));
        // A tool takes an object. The framework's RunAsync<T> puts everything else into one.
        if (!(_schema.Json.TryGetProperty("type", out var type) && type.ToString().Contains("object", StringComparison.Ordinal))) { throw new InvalidOperationException("The schema of the answer has to be the one of an object. Use RunAsync<T> for a list or a single value. Nothing was sent."); }
        Name = Enumerable.Range(1, int.MaxValue).Select(number => number == 1 ? DefaultName : $"{DefaultName}_{number.ToString(CultureInfo.InvariantCulture)}").First(name => !tools.Functions.ContainsKey(name));
    }

    /// <summary>The answer, once the model has given one that fits.</summary>
    public string? Json { get; private set; }

    /// <summary>Whether the session has a rule that allows this function. Only a run like this one adds it.</summary>
    public bool HasRule { get; set; }

    public override string Name { get; }

    public override string Description => "Gives the final answer to the application that asked. Call it once, when the work is done.";

    public override JsonElement JsonSchema => _schema.Json;

    /// <summary>What the prompt asks for beside the caller's own text.</summary>
    /// <param name="sessionId">The run's session.</param>
    /// <param name="codeMode">Whether the model reaches the function only through a script.</param>
    /// <param name="again">Whether a turn has ended without the answer.</param>
    public string Request(string sessionId, bool codeMode, bool again)
    {
        var call = codeMode
            ? $"the function `tools.{AgentTools.ConnectionName(sessionId)}.{Name}` in a script with `{AgentTools.CodeModeAction}`"
            : $"the tool `{AgentTools.OfferedName(sessionId, Name)}`";
        return again
            ? $"You have not given the answer yet. Call {call} now with the final answer. Do not write it as text."
            : $"\nWhen your work is done, call {call} exactly once with the final answer. Its input schema is the form of the answer. Do not write the answer as text.";
    }

    /// <summary>
    /// The framework reads the answer from all text of the response together, so nothing but the answer may be text. The call of this function
    /// is the package's own way to get it, and no tool of the application.
    /// </summary>
    public AgentResponseUpdate WithoutText(AgentResponseUpdate update)
    {
        for (var index = 0; index < update.Contents.Count; index++)
        {
            var content = update.Contents[index];
            if (content is TextContent text) { _text.Append(text.Text); }
            if (content is FunctionCallContent call && call.Name == Name) { _calls.Add(call.CallId); }
            var replacement = content switch
            {
                TextContent written => new TextReasoningContent(written.Text),
                FunctionCallContent { CallId: var id } when _calls.Contains(id) => new AIContent(),
                FunctionResultContent { CallId: var id } when _calls.Contains(id) => new AIContent(),
                _ => null,
            };
            if (replacement is null) { continue; }
            replacement.RawRepresentation = content.RawRepresentation;
            update.Contents[index] = replacement;
        }

        return update;
    }

    /// <summary>The model gave no answer that fits, also after it was asked again.</summary>
    public InvalidOperationException Missing()
    {
        var start = Math.Max(0, _text.Length - MostText);
        return new($"The model did not give the answer in the form that was asked for, also after a reminder. The end of its text: \"{_text.ToString(start, _text.Length - start)}\"");
    }

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        var answer = JsonSerializer.SerializeToElement(arguments.ToDictionary(item => item.Key, item => (JsonElement)item.Value!, StringComparer.Ordinal), AnswerJson.Default.DictionaryStringJsonElement); // OpenCode sends JSON.
        var problems = _schema.Check(answer).Take(MostProblems).ToArray();
        if (problems.Length != 0) { return new($"The answer does not have the form that was asked for:\n- {string.Join("\n- ", problems)}\nCall this again with the corrected answer."); }
        Json = answer.GetRawText();
        return new("The application has the answer. If it is right, end your turn now. If you see a mistake in it, call this again with the corrected answer.");
    }
}
