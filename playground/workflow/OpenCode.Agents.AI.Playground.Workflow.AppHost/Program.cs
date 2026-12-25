var builder = DistributedApplication.CreateBuilder(args);

// The user's own OpenCode with their logins, as a server of its own that ends with this AppHost.
var password = ParameterResourceBuilderExtensions.CreateDefaultPasswordParameter(builder, "opencode-password", special: false);
var opencode = builder.AddExecutable("opencode", "opencode", builder.AppHostDirectory, "serve", "--hostname", "127.0.0.1")
    .WithHttpEndpoint(env: "OPENCODE_PORT", name: "http")
    .WithArgs(static context =>
    {
        var endpoint = ((IResourceWithEndpoints)context.Resource).GetEndpoint("http");
        context.Args.Add("--port");
        context.Args.Add(endpoint.Property(EndpointProperty.TargetPort));
    })
    .WithEnvironment("OPENCODE_PASSWORD", password);

builder.AddDotnetProject("workflow", "../OpenCode.Agents.AI.Playground.Workflow/OpenCode.Agents.AI.Playground.Workflow.csproj")
    .WithEnvironment("OpenCode__Endpoint", opencode.GetEndpoint("http"))
    .WithEnvironment("OpenCode__Password", password)
    .WithEnvironment("Dashboard", builder.Configuration["ASPNETCORE_URLS"]?.Split(';')[0]) // For the link to the trace.
    .WaitFor(opencode);

await builder.Build().RunAsync();
