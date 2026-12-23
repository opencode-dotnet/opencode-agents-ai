using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Answers;
using OpenCode.Agents.AI.Tools;

namespace OpenCode.Agents.AI.Tests.Answers;

public sealed class StructuredAnswerTests
{
    private const string Session = "ses_1";

    internal sealed record Point(int X);

    [Test]
    public async Task The_Last_Answer_That_Fits_Should_Count()
    {
        var answer = Answer(ChatResponseFormat.ForJsonSchema<Point>());

        var refused = await CallAsync(answer, """{"x":"one"}""");
        await Assert.That(answer.Json).IsNull();
        await CallAsync(answer, """{"x":1}""");
        await CallAsync(answer, """{"x":2}""");
        await CallAsync(answer, """{}""");

        await Assert.That(refused).Contains("- x does not fit \"type\": \"integer\"");
        await Assert.That(answer.Json).IsEqualTo("""{"x":2}""");
    }

    [Test]
    public async Task Without_A_Schema_Any_Object_Should_Fit()
    {
        var answer = Answer(ChatResponseFormat.Json);

        await CallAsync(answer, """{"any":[1]}""");

        await Assert.That(answer.Json).IsEqualTo("""{"any":[1]}""");
    }

    [Test]
    public async Task A_Schema_That_Is_No_Object_Should_Be_Refused() =>
        await Assert.That(() => Answer(ChatResponseFormat.ForJsonSchema<int[]>())).Throws<InvalidOperationException>().WithMessageContaining("Use RunAsync<T> for a list", StringComparison.Ordinal);

    [Test]
    [Arguments(false, false, "\nWhen your work is done, call the tool `@_structured_output_3` exactly once")]
    [Arguments(true, true, "You have not given the answer yet. Call the function `tools.@.structured_output_3` in a script with `execute` now")]
    public async Task Request_Should_Name_The_Function_As_The_Model_Reaches_It(bool codeMode, bool again, string expected)
    {
        ArgumentNullException.ThrowIfNull(expected);
        var answer = Answer(ChatResponseFormat.Json, "structured_output", "Structured_Output_2");

        await Assert.That(answer.Request(Session, codeMode, again)).StartsWith(string.Join(AgentTools.ConnectionName(Session), expected.Split('@')));
    }

    [Test]
    public async Task WithoutText_Should_Leave_Only_What_Is_No_Answer()
    {
        var answer = Answer(ChatResponseFormat.Json);
        var raw = new object();
        AIContent[] contents =
        [
            new TextContent("so far") { RawRepresentation = raw }, new FunctionCallContent("1", "structured_output"), new FunctionResultContent("1", "taken"),
            new FunctionCallContent("2", "write"), new FunctionResultContent("2", "written"),
        ];

        var left = contents.SelectMany(content => answer.WithoutText(new AgentResponseUpdate(ChatRole.Assistant, [content])).Contents).ToArray();

        await Assert.That(left.Select(content => content.GetType())).IsEquivalentTo([typeof(TextReasoningContent), typeof(AIContent), typeof(AIContent), typeof(FunctionCallContent), typeof(FunctionResultContent)], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(left[0].RawRepresentation).IsSameReferenceAs(raw);
    }

    [Test]
    public async Task Missing_Should_Show_The_End_Of_What_The_Model_Wrote()
    {
        var answer = Answer(ChatResponseFormat.Json);
        answer.WithoutText(new AgentResponseUpdate(ChatRole.Assistant, new string('a', 300) + "the end"));

        await Assert.That(answer.Missing().Message).IsEqualTo($"The model did not give the answer in the form that was asked for, also after a reminder. The end of its text: \"{new string('a', 193)}the end\"");
    }

    private static StructuredAnswer Answer(ChatResponseFormatJson format, params string[] names) => new(format, new AgentTools(names.Select(name => AIFunctionFactory.Create(() => 1, name))));

    private static async Task<string?> CallAsync(StructuredAnswer answer, string json) =>
        (await answer.InvokeAsync(new AIFunctionArguments(JsonSerializer.Deserialize<JsonElement>(json).EnumerateObject().ToDictionary(item => item.Name, item => (object?)item.Value, StringComparer.Ordinal), StringComparer.Ordinal)))?.ToString();
}
