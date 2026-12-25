using OpenCode.Agents.AI.Playground.Workflow;
using OpenCode.Agents.AI.Playground.Workflow.Components;
using OpenCode.Sdk;
using OpenTelemetry.Trace;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSingleton(services => new OpenCodeClient(new OpenCodeClientOptions
{
    Endpoint = new Uri(services.GetRequiredService<IConfiguration>()["OpenCode:Endpoint"] ?? throw new InvalidOperationException("Start this app through its AppHost.")),
    Password = services.GetRequiredService<IConfiguration>()["OpenCode:Password"],
}));
builder.Services.AddSingleton<BugRun>();
if (!string.IsNullOrEmpty(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
{
    // This app's own activity, the steps of the workflow, and the runs of the agents: one trace.
    builder.Services.AddOpenTelemetry().WithTracing(tracing => tracing.AddSource(BugRun.Source.Name, "Microsoft.Agents.AI.Workflows", "Experimental.Microsoft.Agents.AI").AddOtlpExporter());
}

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapPreparedModel();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
await app.RunAsync();
