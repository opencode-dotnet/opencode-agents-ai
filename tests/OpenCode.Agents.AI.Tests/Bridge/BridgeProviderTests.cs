using System.Text.Json;
using OpenCode.Agents.AI.Bridge;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Bridge;

public sealed class BridgeProviderTests
{
    private static readonly IReadOnlyDictionary<string, JsonElement> Extra = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["x"] = JsonSerializer.SerializeToElement(1) };

    [Test]
    public async Task From_Should_Carry_The_Models_Fields_Over_With_The_Names_Of_OpenCodes_Configuration()
    {
        var model = new ConfigModel
        {
            ModelId = "real",
            Name = "Coder",
            Family = "f",
            Compatibility = new ModelCompatibility { MaxTokensField = ModelMaxTokensField.MaxTokens, StreamUsage = false },
            Settings = new ConfigModelSettings { AdditionalProperties = Extra },
            Body = Extra,
            Variants = [new ConfigModelVariants { Id = "high", Settings = new ConfigModelVariantSettings { AdditionalProperties = Extra }, Body = Extra }],
            Capabilities = new ConfigModelCapabilities { Tools = true, Input = ["text"], Temperature = false },
            Cost = ConfigModelPricing.FromConfigModelCost(new ConfigModelCost { Input = 1.5, Output = 2, Cache = new ConfigModelCostCache { Read = 0.5 } }),
            Limit = new ConfigModelLimit { Context = 1000, Output = 100 },
        };

        var sent = JsonSerializer.Serialize(new BridgeRegister("r", "s", [], BridgeAdditionsTests.None with { Providers = new Dictionary<string, BridgeProvider>(StringComparer.Ordinal) { ["own"] = BridgeProvider.From("own", Provider(model)) } }), BridgeJson.Default.BridgeRegister);

        await Assert.That(sent).IsEqualTo("""{"registration":"r","session":"s","hooks":[],"additions":{"providers":{"own":{"package":"@opencode/ai/providers/openai-compatible","models":{"m":{"modelID":"real","name":"Coder","family":"f","compatibility":{"maxTokensField":"max_tokens","streamUsage":false},"settings":{"x":1},"body":{"x":1},"variants":[{"id":"high","settings":{"x":1},"body":{"x":1}}],"capabilities":{"tools":true,"input":["text"],"temperature":false},"cost":[{"input":1.5,"output":2,"cache":{"read":0.5}}],"limit":{"context":1000,"output":100}}}}},"agents":{},"skills":{},"mcpServers":{}}}""");
    }

    public static IEnumerable<Func<(ConfigModel Model, string Field)>> Unsupported()
    {
        var secret = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["apiKey"] = JsonSerializer.SerializeToElement("k") };
        yield return () => (new ConfigModel { Type = ModelType.Chat }, "Type");
        yield return () => (new ConfigModel { ReleaseDate = "2026-01-01" }, "ReleaseDate");
        yield return () => (new ConfigModel { Package = "p" }, "Package");
        yield return () => (new ConfigModel { Realtime = new ModelRealtime { Protocol = "p" } }, "Realtime");
        yield return () => (new ConfigModel { Headers = new Dictionary<string, string>(StringComparer.Ordinal) }, "Headers");
        yield return () => (new ConfigModel { Disabled = false }, "Disabled");
        yield return () => (new ConfigModel { Settings = new ConfigModelSettings { Compaction = new ProviderCompactionSummary() } }, "Settings.Compaction");
        yield return () => (new ConfigModel { Settings = new ConfigModelSettings { Cache = new ProviderCache() } }, "Settings.Cache");
        yield return () => (new ConfigModel { Settings = new ConfigModelSettings { Encoding = default(ProviderEncoding) } }, "Settings.Encoding");
        yield return () => (new ConfigModel { Capabilities = new ConfigModelCapabilities { Reasoning = new ConfigModelReasoningUnsupported() } }, "Capabilities.Reasoning");
        yield return () => (new ConfigModel { Capabilities = new ConfigModelCapabilities { Freeform = [] } }, "Capabilities.Freeform");
        yield return () => (new ConfigModel { Cost = ConfigModelPricing.FromUnknown(JsonSerializer.SerializeToElement("free")) }, "Cost");
        yield return () => (new ConfigModel { Variants = [new ConfigModelVariants { Id = "v", Headers = new Dictionary<string, string>(StringComparer.Ordinal) }] }, "Variants.Headers");
        yield return () => (new ConfigModel { Variants = [new ConfigModelVariants { Id = "v", Settings = new ConfigModelVariantSettings { Compaction = new ProviderCompactionSummary() } }] }, "Variants.Settings.Compaction");
        yield return () => (new ConfigModel { Variants = [new ConfigModelVariants { Id = "v", Settings = new ConfigModelVariantSettings { Encoding = default(ProviderEncoding) } }] }, "Variants.Settings.Encoding");
        yield return () => (new ConfigModel { Variants = [new ConfigModelVariants { Id = "v", Settings = new ConfigModelVariantSettings { AdditionalProperties = secret } }] }, "Variants.Settings.apiKey");
    }

    [Test]
    [MethodDataSource(nameof(Unsupported))]
    public async Task From_Should_Name_A_Field_That_Is_Not_Passed_On(ConfigModel model, string field) =>
        await Assert.That(() => BridgeProvider.From("own", Provider(model))).Throws<InvalidOperationException>()
            .WithMessage($"The provider 'own' cannot be used: its model 'm' sets '{field}', which this package does not pass on. Headers belong into 'OpenCodeProvider.Headers'.", StringComparison.Ordinal);

    [Test]
    [Arguments("baseURL")]
    [Arguments("headers")]
    [Arguments("apiKey")]
    [Arguments("authToken")]
    [Arguments("accessToken")]
    [Arguments("gatewayApiKey")]
    public async Task From_Should_Refuse_An_Address_Or_A_Key_In_The_Settings(string name)
    {
        var settings = new ConfigModelSettings { AdditionalProperties = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { [name] = JsonSerializer.SerializeToElement("x") } };

        await Assert.That(() => BridgeProvider.From("own", Provider(new ConfigModel { Settings = settings }))).Throws<InvalidOperationException>().WithMessageContaining($"'Settings.{name}'", StringComparison.Ordinal);
    }

    [Test]
    [Arguments("aisdk:@ai-sdk/groq")]
    [Arguments("@opencode/ai/providers/amazon-bedrock")]
    [Arguments("@opencode/ai/providers/google-vertex")]
    public async Task From_Should_Refuse_A_Package_That_Can_Read_A_Key_Of_The_Server(string package) =>
        await Assert.That(() => BridgeProvider.From("own", Provider(new ConfigModel(), package))).Throws<InvalidOperationException>().WithMessageContaining("OnSessionModelRequest", StringComparison.Ordinal);

    /// <summary>The SDK cannot write these types as JSON for others, so the package does it by hand. A new property must be passed on, or refused by name.</summary>
    [Test]
    [Arguments(typeof(ConfigModel), "Body Capabilities Compatibility Cost Disabled Family Headers Limit ModelId Name Package Realtime ReleaseDate Settings Type Variants")]
    [Arguments(typeof(ModelCompatibility), "CacheFormat MaxTokensField MediaInput ReasoningField RequireAssistantAfterTool RequireFinishReason RequireReasoning RequireSignature StreamUsage SupportsEffortUpdates SupportsPromptCacheKey SupportsSystemUpdates SupportsThinkingBlockBinding")]
    [Arguments(typeof(ConfigModelSettings), "AdditionalProperties Cache Compaction Encoding")]
    [Arguments(typeof(ConfigModelVariants), "Body Headers Id Settings")]
    [Arguments(typeof(ConfigModelVariantSettings), "AdditionalProperties Compaction Encoding")]
    [Arguments(typeof(ConfigModelCapabilities), "Freeform Input Output Reasoning Temperature Tools")]
    [Arguments(typeof(ConfigModelCost), "Cache Input Output Tier")]
    [Arguments(typeof(ConfigModelCostTier), "Size Type")]
    [Arguments(typeof(ConfigModelCostCache), "Read Write")]
    [Arguments(typeof(ConfigModelLimit), "Context Input Output")]
    [Arguments(typeof(ConfigAgent), "Color Description Disabled Hidden Mode Model Permissions Request Steps System")]
    [Arguments(typeof(ConfigAgentRequest), "Body Headers")]
    [Arguments(typeof(ConfigModelSelectionExplicit), "Model ProviderId Variant")]
    [Arguments(typeof(PermissionRule), "Action Effect Resource")]
    public async Task The_Sdk_Should_Have_No_Field_That_The_Package_Does_Not_Know(Type type, string known)
    {
        ArgumentNullException.ThrowIfNull(type);
        await Assert.That(string.Join(' ', type.GetProperties().Select(property => property.Name).Order(StringComparer.Ordinal))).IsEqualTo(known);
    }

    private static OpenCodeProvider Provider(ConfigModel model, string package = "@opencode/ai/providers/openai-compatible") => new()
    {
        Package = package,
        BaseUrl = new Uri("https://gateway.example.com/v1"),
        ApiKey = "secret-key",
        Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["X-Tenant"] = "secret-tenant" },
        Models = new Dictionary<string, ConfigModel>(StringComparer.Ordinal) { ["m"] = model },
    };
}
