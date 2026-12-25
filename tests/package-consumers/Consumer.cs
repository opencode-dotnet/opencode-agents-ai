using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using OpenCode.Agents.AI;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace PackageConsumer;

/// <summary>What an application does with the installed package: one run with a hook, against a real OpenCode whose model is played here.</summary>
public static class Consumer
{
    public static async Task RunAsync()
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "package-consumer-" + Guid.NewGuid().ToString("N"))).FullName;
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        // OpenCode looks for configuration in every folder above. On Windows the user's own is there, so this one stands for it.
        File.WriteAllText(Path.Combine(Directory.CreateDirectory(Path.Combine(root, ".opencode", "agents")).FullName, "from-above.md"), "---\ndescription: x\n---\nx\n");
        using var model = new HttpListener();
        try
        {
            var address = Listen(model);
            await using var server = await OpenCodeServer.StartAsync(new OpenCodeServerOptions
            {
                Command = [Environment.GetEnvironmentVariable("OPENCODE_CLI") ?? throw new InvalidOperationException("Set OPENCODE_CLI to the path of the OpenCode executable."), "serve"],
                WorkingDirectory = work,
                Environment = Boundary(root, address),
            }.AddAgentBridge());
            using var client = server.CreateClient();
            await using var agent = new OpenCodeAgent(client, new OpenCodeAgentOptions
            {
                Directory = work,
                Model = new ModelRef { ProviderId = "p", Id = "m" },
                // A run with a hook fails when OpenCode has not loaded the plugin that the package puts beside the program.
                Hooks = new OpenCodeHooks { OnToolExecuteBefore = (_, _) => default },
            });

            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(2)); // Only ends a hang.
            var response = await agent.RunAsync("Hello", cancellationToken: limit.Token);

            if (response.Text != "done") { throw new InvalidOperationException($"The answer was '{response.Text}'."); }
            // After the run, because OpenCode has loaded the directory then.
            var agents = await client.Agents.ListAgentsAsync(new AgentListRequest { Location = new LocationSelector { Directory = work } });
            if (agents.Agents.Any(found => found.Id == "from-above")) { throw new InvalidOperationException("OpenCode has read the configuration of a folder above."); }
            Console.WriteLine($"The package works on {RuntimeInformation.FrameworkDescription}.");
        }
        finally
        {
            model.Close();
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>Answers every request to the model with the same word.</summary>
    private static string Listen(HttpListener model)
    {
        using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            model.Prefixes.Add($"http://127.0.0.1:{((IPEndPoint)probe.LocalEndPoint!).Port}/");
        }

        model.Start();
        _ = Task.Run(async () =>
        {
            var answer = Encoding.UTF8.GetBytes("""
                data: {"id":"x","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"delta":{"role":"assistant","content":"done"},"finish_reason":null}]}

                data: {"id":"x","object":"chat.completion.chunk","created":1,"model":"m","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

                data: [DONE]


                """.Replace("\r", ""));
            while (model.IsListening)
            {
                var context = await model.GetContextAsync();
                try
                {
                    context.Response.ContentType = "text/event-stream";
                    await context.Response.OutputStream.WriteAsync(answer, 0, answer.Length);
                    context.Response.Close();
                }
                catch (HttpListenerException)
                {
                    // OpenCode hangs up once it has read the end of the answer, so the last bytes can fail. The next request still needs an answer.
                    context.Response.Abort();
                }
            }
        });
        return string.Join("", model.Prefixes);
    }

    /// <summary>OpenCode reads and writes only below the folder of this run.</summary>
    private static Dictionary<string, string> Boundary(string root, string model)
    {
        var environment = new Dictionary<string, string>
        {
            ["OPENCODE_DISABLE_AUTOUPDATE"] = "1",
            ["OPENCODE_DISABLE_CLAUDE_CODE"] = "1",
            ["OPENCODE_DISABLE_PROJECT_CONFIG"] = "1",
            ["OPENCODE_CONFIG_CONTENT"] = """{"providers":{"p":{"package":"@opencode/ai/providers/openai-compatible","settings":{"baseURL":"ADDRESSv1","apiKey":"none"},"models":{"m":{}}}}}""".Replace("ADDRESS", model),
        };
        foreach (var name in new[] { "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "ProgramData", "XDG_DATA_HOME", "XDG_CACHE_HOME", "XDG_CONFIG_HOME", "XDG_STATE_HOME" })
        {
            environment[name] = Directory.CreateDirectory(Path.Combine(root, ".home", name)).FullName;
        }

        return environment;
    }
}
