using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.Answers;

namespace OpenCode.Agents.AI.Tests.Answers;

/// <summary>Every schema here is one that .NET writes for a type, as it reaches an agent through <c>RunAsync&lt;T&gt;</c>.</summary>
public sealed class AnswerSchemaTests
{
    [JsonConverter(typeof(JsonStringEnumConverter<Level>))]
    internal enum Level { Low, High }

    internal sealed record Part(string Name, int? Size);
    internal sealed record Report(string Title, int Count, Level Level, double? Score, Part Nested, IReadOnlyList<Part> Parts, IReadOnlyDictionary<string, Part> Map, Level? Maybe, object Any);
    internal sealed record Tree(string Name, Tree? Child, IReadOnlyList<Tree> More);
    internal sealed record Texts(TimeSpan Span, DateTimeOffset Moment, DateTime Day, Guid Id, Uri Link, Version Version, char Letter);
    [JsonPolymorphic, JsonDerivedType(typeof(Cat), "cat"), JsonDerivedType(typeof(Dog), "dog")]
    internal abstract record Animal(string Name);
    internal sealed record Cat(string Name, int Lives) : Animal(Name);
    internal sealed record Dog(string Name, bool Barks) : Animal(Name);
#if NET
    internal sealed record Limits(
        [property: Range(1, 5)] int Stars, [property: Range(1.0, 2.0, MinimumIsExclusive = true, MaximumIsExclusive = true)] double Share, [property: Range(typeof(decimal), "1", "2")] decimal Money, [property: StringLength(3, MinimumLength = 2)] string Code,
        [property: RegularExpression("^x+$")] string Mark, [property: Length(1, 2)] int[] Few, [property: Base64String] string Data, [property: DeniedValues("no")] string Word, [property: EmailAddress] string Mail);
#endif
    /// <summary>A <c>double</c> holds none of these three exactly.</summary>
    internal sealed record Exact([property: Range(typeof(long), "9007199254740993", "9007199254740995")] long Big);
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Strict(string A);

    private const string GoodReport = """{"title":"t","count":1,"level":"Low","score":1.5,"nested":{"name":"n","size":null},"parts":[{"name":"p","size":2}],"map":{"k":{"name":"n","size":1}},"maybe":null,"any":[1]}""";
    private const string GoodTexts = """{"span":"1.02:03:04","moment":"2026-01-01T00:00:00Z","day":"2026-01-01T00:00:00","id":"0f8fad5b-d9cb-469f-a165-70867728950e","link":"https://example.com","version":"1.2.3","letter":"a"}""";
#if NET
    private const string GoodLimits = """{"stars":5,"share":1.5,"money":1,"code":"abc","mark":"xx","few":[1],"data":"AAAA","word":"yes","mail":"nobody checks this"}""";
#endif

    public static IEnumerable<Func<(Type Type, string Answer, string Wrong)>> Answers()
    {
        yield return () => (typeof(Report), GoodReport, "");
        yield return () => (typeof(Report), Change(GoodReport, "title", null), "title is missing");
        yield return () => (typeof(Report), Change(GoodReport, "extra", "1"), "");
        yield return () => (typeof(Report), Change(GoodReport, "count", "\"1\""), "count does not fit \"type\": \"integer\"");
        yield return () => (typeof(Report), Change(GoodReport, "count", "1.0"), "count does not fit \"type\": \"integer\"");
        yield return () => (typeof(Report), Change(GoodReport, "score", "null"), "");
        yield return () => (typeof(Report), Change(GoodReport, "level", "\"Middle\""), "level does not fit \"enum\": [\"Low\",\"High\"]");
        yield return () => (typeof(Report), Change(GoodReport, "maybe", "\"High\""), "");
        yield return () => (typeof(Report), Change(GoodReport, "nested", "null"), "nested does not fit \"type\": \"object\"");
        yield return () => (typeof(Report), Change(GoodReport, "parts", """[{"name":"p","size":2},{"size":true}]"""), "parts[1].size does not fit \"type\": [\"integer\",\"null\"] | parts[1].name is missing");
        yield return () => (typeof(Report), Change(GoodReport, "map", """{"k":{"name":1,"size":1}}"""), "map.k.name does not fit \"type\": \"string\"");
        yield return () => (typeof(Report), "[]", "the answer does not fit \"type\": \"object\"");
        yield return () => (typeof(Tree), """{"name":"a","child":{"name":"b","child":null,"more":[]},"more":[{"name":"c","child":null,"more":[]}]}""", "");
        yield return () => (typeof(Tree), """{"name":"a","child":{"name":"b","child":{"name":"c","more":[]},"more":[]},"more":[]}""", "child.child.child is missing");
        yield return () => (typeof(Tree), """{"name":"a","child":null,"more":[{"name":"b","child":null,"more":[{"child":null,"more":[]}]}]}""", "more[0].more[0].name is missing");
        yield return () => (typeof(IReadOnlyList<Tree>), """{"data":[{"name":"a","child":null,"more":[{"name":"b","child":null}]}]}""", "data[0].more[0].more is missing");
        yield return () => (typeof(IReadOnlyList<Part>), """{"data":[{"name":"p","size":2}]}""", "");
        yield return () => (typeof(IReadOnlyList<Part>), """[{"name":"p","size":2}]""", "the answer does not fit \"type\": \"object\"");
        yield return () => (typeof(int), """{"data":"x"}""", "data does not fit \"type\": \"integer\"");
        yield return () => (typeof(Texts), GoodTexts, "");
        yield return () => (typeof(Texts), Change(GoodTexts, "version", "\"one\""), "version does not fit \"$comment\": ");
        yield return () => (typeof(Texts), Change(GoodTexts, "span", "\"00:90:00\""), "span does not fit \"$comment\": \"Represents a System.TimeSpan value.\"");
        yield return () => (typeof(Texts), Change(GoodTexts, "moment", "\"tomorrow\""), "moment does not fit \"format\": \"date-time\"");
        yield return () => (typeof(Texts), Change(GoodTexts, "id", "\"7\""), "id does not fit \"format\": \"uuid\"");
        yield return () => (typeof(Texts), Change(GoodTexts, "link", "\"http://\""), "link does not fit \"format\": \"uri\"");
        yield return () => (typeof(Texts), Change(GoodTexts, "letter", "\"ab\""), "letter does not fit \"maxLength\": 1");
        yield return () => (typeof(Animal), """{"$type":"cat","name":"n","lives":9}""", "");
        yield return () => (typeof(Animal), """{"$type":"cat","name":"n","barks":true}""", "lives is missing");
        yield return () => (typeof(Animal), """{"$type":"cow","name":"n"}""", "the answer has to begin with \"$type\": \"cat\" or \"$type\": \"dog\"");
        // .NET reads the name of the type only as the first property.
        yield return () => (typeof(Animal), """{"name":"n","lives":9,"$type":"cat"}""", "the answer has to begin with \"$type\": \"cat\" or \"$type\": \"dog\"");
        yield return () => (typeof(Exact), """{"big":9007199254740993}""", "");
        yield return () => (typeof(Exact), """{"big":9007199254740992}""", "big does not fit \"minimum\": ");
        yield return () => (typeof(Strict), """{"a":"x"}""", "");
        yield return () => (typeof(Strict), """{"a":"x","b":1}""", "b is not allowed");
#if NET
        yield return () => (typeof(Limits), GoodLimits, "");
        yield return () => (typeof(Limits), Change(GoodLimits, "stars", "6"), "stars does not fit \"maximum\": 5");
        yield return () => (typeof(Limits), Change(GoodLimits, "stars", "0"), "stars does not fit \"minimum\": 1");
        yield return () => (typeof(Limits), Change(GoodLimits, "share", "1"), "share does not fit \"exclusiveMinimum\": ");
        yield return () => (typeof(Limits), Change(GoodLimits, "share", "2"), "share does not fit \"exclusiveMaximum\": ");
        yield return () => (typeof(Limits), Change(GoodLimits, "money", "3"), "money does not fit \"maximum\": \"2\"");
        yield return () => (typeof(Limits), Change(GoodLimits, "code", "\"a\""), "code does not fit \"minLength\": 2");
        yield return () => (typeof(Limits), Change(GoodLimits, "mark", "\"y\""), "mark does not fit \"pattern\": \"^x\\u002B$\"");
        yield return () => (typeof(Limits), Change(GoodLimits, "few", "[]"), "few does not fit \"minItems\": 1");
        yield return () => (typeof(Limits), Change(GoodLimits, "few", "[1,2,3]"), "few does not fit \"maxItems\": 2");
        yield return () => (typeof(Limits), Change(GoodLimits, "data", "\"?\""), "data does not fit \"contentEncoding\": \"base64\"");
        yield return () => (typeof(Limits), Change(GoodLimits, "word", "\"no\""), "word does not fit \"not\": ");
        yield return () => (typeof(DateOnly), """{"data":"2026-01-01"}""", "");
        yield return () => (typeof(DateOnly), """{"data":"01.01.2026"}""", "data does not fit \"format\": \"date\"");
        yield return () => (typeof(TimeOnly), """{"data":"10:20:30"}""", "");
        yield return () => (typeof(TimeOnly), """{"data":"25:20:30"}""", "data does not fit \"format\": \"time\"");
#endif
    }

    [Test]
    [MethodDataSource(nameof(Answers))]
    public async Task Check_Should_Find_What_Is_Wrong_With_An_Answer(Type type, string answer, string wrong)
    {
        ArgumentNullException.ThrowIfNull(wrong);
        var problems = string.Join(" | ", new AnswerSchema(await SchemaAsync(type)).Check(JsonSerializer.Deserialize<JsonElement>(answer)));

        if (wrong.Length == 0) { await Assert.That(problems).IsEmpty(); }
        else { await Assert.That(problems).StartsWith(wrong); }
    }

    [JsonPolymorphic, JsonDerivedType(typeof(Bee), "bee"), JsonDerivedType(typeof(Ant), "ant")]
    internal abstract record Insect(int Age, Insect? Child);
    internal sealed record Bee(int Age, Insect? Child, bool Stings) : Insect(Age, Child);
    internal sealed record Ant(int Age, Insect? Child, int Legs) : Insect(Age, Child);

    /// <summary>When both forms are tried on each level, this takes longer than anybody waits.</summary>
    [Test]
    [Timeout(20_000)]
    [Arguments("3", "")]
    [Arguments("true", "@legs does not fit \"type\": \"integer\"")]
    public async Task A_Deep_Answer_Of_A_Polymorphic_Type_Should_Be_Checked_Once(string legs, string wrong, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(wrong);
        var answer = Enumerable.Range(0, 50).Aggregate("{\"$type\":\"ant\",\"child\":null,\"age\":1,\"legs\":" + legs + "}", (inner, _) => "{\"$type\":\"ant\",\"child\":" + inner + ",\"age\":1,\"legs\":3}");
        var schema = new AnswerSchema(await SchemaAsync(typeof(Insect)));

        var problems = await Task.Run(() => string.Join(" | ", schema.Check(JsonSerializer.Deserialize<JsonElement>(answer))), cancellationToken);

        await Assert.That(problems).IsEqualTo(string.Join(string.Concat(Enumerable.Repeat("child.", 50)), wrong.Split('@')));
    }

    /// <summary>What the check lets through, .NET can read: the check would be of no use when <c>Result</c> threw after it.</summary>
    [Test]
    [MethodDataSource(nameof(Answers))]
    public async Task An_Answer_Without_A_Problem_Should_Be_Readable(Type type, string answer, string wrong)
    {
        ArgumentNullException.ThrowIfNull(wrong);
        if (wrong.Length != 0 || type is null) { return; }
        var value = JsonNode.Parse(answer)!; // No answer here is null.
        var read = (IsWrapped(type) ? value["data"] : value).Deserialize(type, AgentAbstractionsJsonUtilities.DefaultOptions);

        await Assert.That(read).IsNotNull();
    }

    public static IEnumerable<Func<(Type Type, string[] Texts)>> TextTypes()
    {
        yield return () => (typeof(TimeSpan), ["01:30:00", "00:90:00", "24:00:00", "1.23:59:59", "1.24:00:00", "99999999.00:00:00", "-00:00:01", "00:00:01.1234567", "00:00:01.12345678", "1:00:00"]);
        yield return () => (typeof(Version), ["1.2", "1.2.3.4", "1", "1.2.3.4.5", "99999999999.1", "1.2-beta"]);
        yield return () => (typeof(DateTime), ["2026-01-01T00:00:00Z", "2026-01-01T00:00:00", "2026-01-01", "2026-02-30T00:00:00Z", "2026-01-01T25:00:00Z", "2026-01-01 00:00:00", "2026-01-01T00:00:00+99:00", "1/1/2026"]);
        yield return () => (typeof(DateTimeOffset), ["2026-01-01T00:00:00+03:00", "2026-01-01T00:00:00", "2026-01-01", "0001-01-01T00:00:00+03:00", "2026-13-01T00:00:00Z"]);
        yield return () => (typeof(Guid), ["0f8fad5b-d9cb-469f-a165-70867728950e", "{0f8fad5b-d9cb-469f-a165-70867728950e}", "0f8fad5bd9cb469fa16570867728950e", "0f8fad5b"]);
        yield return () => (typeof(Uri), ["https://example.com", "a/b", "http://", ""]);
        yield return () => (typeof(char), ["a", "", "ab", "\U0001F600"]);
#if NET
        yield return () => (typeof(DateOnly), ["2026-01-01", "2026-02-30", "2026-1-1", "2026-01-01T00:00:00"]);
        yield return () => (typeof(TimeOnly), ["10:20:30", "10:20:30.1234567", "10:20", "24:00:00", "1.10:00:00", "-01:00:00", "10:20:30Z"]);
#endif
    }

    /// <summary>What .NET writes into the schema of a text can allow more than .NET reads. The check must not.</summary>
    [Test]
    [MethodDataSource(nameof(TextTypes))]
    public async Task Check_Should_Pass_No_Text_That_Dotnet_Cannot_Read(Type type, string[] texts)
    {
        ArgumentNullException.ThrowIfNull(texts);
        var schema = new AnswerSchema(await SchemaAsync(type));

        var passed = texts.Where(text => !schema.Check(JsonSerializer.SerializeToElement(new Dictionary<string, string>(StringComparer.Ordinal) { ["data"] = text })).Any()).ToArray();

        await Assert.That(passed).Contains(texts[0]);
        await Assert.That(passed.Where(text => !IsReadable(type, text))).IsEmpty();
    }

    private static bool IsReadable(Type type, string text)
    {
        try { return JsonSerializer.Deserialize(JsonSerializer.Serialize(text), type, AgentAbstractionsJsonUtilities.DefaultOptions) is not null; }
        catch (JsonException) { return false; }
    }

    [Test]
    [Arguments("""{"type":"object","properties":{"a":{"if":{}}}}""", "'if'")]
    [Arguments("""{"items":{"patternProperties":{}}}""", "'patternProperties'")]
    [Arguments("""{"$defs":{"a":{"oneOf":[]}}}""", "'oneOf'")]
    [Arguments("""{"anyOf":[{"properties":{}},{"properties":{"a":true}}]}""", "'anyOf with several forms without a name'")]
    [Arguments("""{"$ref":"#/properties/a"}""", "'$ref #/properties/a'")]
    [Arguments("""{"minimum":"1/1/2020"}""", "'minimum \"1/1/2020\"'")]
    [Arguments("""{"$ref":"https://example.com"}""", "'$ref https://example.com'")]
    public async Task A_Schema_That_Nobody_Would_Check_Should_Be_Refused(string schema, string word) =>
        await Assert.That(() => new AnswerSchema(JsonSerializer.Deserialize<JsonElement>(schema))).Throws<InvalidOperationException>()
            .WithMessage($"The schema of the answer uses {word}, which this package cannot check. Nothing was sent.", StringComparison.Ordinal);

    [Test]
    [Arguments("""{"$ref":"#"}""", "1")]
    [Arguments("""{"pattern":"^(a+)+$"}""", "\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!\"")]
    public async Task A_Schema_Without_An_End_Should_Not_Hold_Up_The_Run(string schema, string answer) =>
        await Assert.That(new AnswerSchema(JsonSerializer.Deserialize<JsonElement>(schema)).Check(JsonSerializer.Deserialize<JsonElement>(answer))).Count().IsEqualTo(1);

    /// <summary>.NET reads 64 levels of JSON, and a list in an object takes two.</summary>
    [Test]
    [Arguments("""{"name":"a","child":@,"more":[]}""", """{"name":"a","child":null,"more":[]}""", 60)]
    [Arguments("""{"name":"a","child":null,"more":[@]}""", """{"name":"a","child":null,"more":[]}""", 30)]
    public async Task A_Deep_Tree_That_Dotnet_Can_Read_Should_Pass(string level, string last, int levels)
    {
        ArgumentNullException.ThrowIfNull(level);
        var tree = Enumerable.Range(0, levels).Aggregate(last, (inner, _) => string.Join(inner, level.Split('@')));

        await Assert.That(new AnswerSchema(await SchemaAsync(typeof(Tree))).Check(JsonSerializer.Deserialize<JsonElement>(tree))).IsEmpty();
        await Assert.That(JsonSerializer.Deserialize<Tree>(tree, AgentAbstractionsJsonUtilities.DefaultOptions)).IsNotNull();
    }

    [Test]
    public async Task A_List_Whose_References_Are_Right_Should_Stay_As_It_Is()
    {
        var repaired = new AnswerSchema(await SchemaAsync(typeof(IReadOnlyList<Tree>))).Json;

        await Assert.That(repaired.GetRawText()).Contains("\"$ref\":\"#/properties/data/items\"").And.DoesNotContain("\"$ref\":\"#/items");
        await Assert.That(new AnswerSchema(repaired).Json.GetRawText()).IsEqualTo(repaired.GetRawText());
    }

    /// <summary>The framework puts everything that is no object into the field <c>data</c> of one.</summary>
    private static bool IsWrapped(Type type) => type == typeof(int) || type.IsGenericType || type.Name is "DateOnly" or "TimeOnly";

    private static string Change(string json, string field, string? value)
    {
        var changed = JsonNode.Parse(json)!.AsObject(); // The constants above are objects.
        if (value is null) { changed.Remove(field); }
        else { changed[field] = JsonNode.Parse(value); }
        return changed.ToJsonString();
    }

    /// <summary>The schema that an agent gets from the framework's own <c>RunAsync&lt;T&gt;</c>.</summary>
    private static async Task<JsonElement> SchemaAsync(Type type)
    {
        var agent = new Listener();
        var run = typeof(AIAgent).GetMethods().Single(method => method is { Name: "RunAsync", IsGenericMethodDefinition: true } && method.GetParameters()[0].ParameterType == typeof(string)).MakeGenericMethod(type);
        await (Task)run.Invoke(agent, ["Hello", null, null, null, CancellationToken.None])!; // It returns a task.
        return agent.Schema;
    }

    private sealed class Listener : AIAgent
    {
        public JsonElement Schema { get; private set; }

        protected override Task<AgentResponse> RunCoreAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default)
        {
            Schema = ((ChatResponseFormatJson)options!.ResponseFormat!).Schema!.Value; // RunAsync<T> sets them.
            return Task.FromResult(new AgentResponse());
        }

        protected override IAsyncEnumerable<AgentResponseUpdate> RunCoreStreamingAsync(IEnumerable<ChatMessage> messages, AgentSession? session = null, AgentRunOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        protected override ValueTask<AgentSession> CreateSessionCoreAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();

        protected override ValueTask<JsonElement> SerializeSessionCoreAsync(AgentSession session, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        protected override ValueTask<AgentSession> DeserializeSessionCoreAsync(JsonElement serializedState, JsonSerializerOptions? jsonSerializerOptions = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
