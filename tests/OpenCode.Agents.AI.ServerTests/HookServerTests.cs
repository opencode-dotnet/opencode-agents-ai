using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using OpenCode.Agents.AI.ServerTests.Support;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;
using TUnit.Assertions.Enums;

namespace OpenCode.Agents.AI.ServerTests;

/// <summary>What the hooks see and change in a real OpenCode server.</summary>
[ClassDataSource<OpenCodeFixture>(Shared = SharedType.PerTestSession)]
[ParallelLimiter<FewDirectories>]
public sealed class HookServerTests(OpenCodeFixture fixture)
{
    [Test]
    [Arguments("a reason", "Not here.", null)]
    [Arguments("an error", "The application's check of this call failed, so the call was refused.", null)]
    [Arguments("another input", null, "changed")]
    [Arguments("another tool", "from the note", null)]
    public async Task OnToolExecuteBefore_Should_Refuse_Or_Change_A_Call(string change, string? result, string? written)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(directory, "note.txt", "from the note");
        await using var agent = OpenCodeFixture.Agent(client, directory, Before(call =>
        {
            switch (change)
            {
                case "a reason": throw new OpenCodeToolException("Not here.");
                case "an error": throw new InvalidOperationException("a secret");
                case "another input": call.Input = JsonSerializer.SerializeToElement(new { path = "file.txt", content = "changed" }); break;
                default: (call.Tool, call.Input) = ("read", JsonSerializer.SerializeToElement(new { path = "note.txt" })); break;
            }
        }));

        var response = await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo(written);
        if (result is not null) { await Assert.That(OpenCodeFixture.Results(response)).Contains(result); }
    }

    [Test]
    [Arguments("a result", false)]
    [Arguments("a result", true)]
    [Arguments("an error", false)]
    [Arguments("an error", true)]
    public async Task OnToolExecuteAfter_Should_Keep_A_Secret_From_The_Model_And_The_History(string kind, bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var secret = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(directory, "file.txt", secret);
        await OpenCodeFixture.WriteAsync(directory, secret, "");
        await OpenCodeFixture.WriteAsync(directory, "binary.dat", "\0\0\0\0");
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteAfter = (call, _) =>
            {
                if (call.Tool == "execute") { return default; } // It shows what the script got.
                if (call.Result is not null) { call.Result = new ToolExecuteAfterResult { Content = [new ToolTextContent { Text = "***" }], Output = JsonSerializer.SerializeToElement("***") }; }
                else { call.Error = new ToolExecuteAfterError { Message = "***" }; }
                return default;
            },
        }, codeMode);
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var read = kind == "a result" ? "file.txt" : "binary.dat";
        var script = kind == "a result" ? "return await tools.glob({pattern: '*'})" : $"try {{ await tools.read({{path: '{read}'}}) }} catch (error) {{ return error.message }}";
        // A script gets the list of the files from the output, not from the content. The path of the failed read is in its error, and in the call itself, so the test looks for the text around it.
        var hidden = kind == "a result" ? secret : "Cannot read";

        var response = await agent.RunAsync(Script.Of([codeMode ? Script.Code(script) : Script.Read(read)]), session);

        await Assert.That(OpenCodeFixture.Results(response)).Contains("***").And.DoesNotContain(hidden);
        await Assert.That(await fixture.StoredAsync(session.SessionId!)).DoesNotContain(hidden); // The run has created the session.
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains(secret, StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>OpenCode makes a text of the output for a result without content.</summary>
    [Test]
    public async Task OnToolExecuteAfter_Should_Leave_The_Model_Nothing_When_It_Empties_The_Content()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var secret = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(directory, secret, "");
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnToolExecuteAfter = (call, _) => { call.Result = call.Result! with { Content = [] }; return default; } }); // The tool does not fail.
        var session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await agent.RunAsync(Script.Of([new Step("glob", new { pattern = "*" })]), session);

        await Assert.That(await fixture.StoredAsync(session.SessionId!)).Contains("glob"); // The run has created the session.
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains(secret, StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>OpenCode gives a script the cause of a failure, where the model gets the tool's own message.</summary>
    [Test]
    public async Task OnToolExecuteAfter_Should_See_The_Error_That_A_Script_Gets()
    {
        using var client = fixture.Server.CreateClient();
        var seen = new ConcurrentQueue<string?>();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnToolExecuteAfter = (call, _) =>
            {
                if (call.Tool == "shell") { seen.Enqueue(call.Error?.Message); }
                return default;
            },
        }, codeMode: true);

        var response = await agent.RunAsync(Script.Of([Script.Code("try { await tools.shell({command: 'echo x', cwd: 'nowhere'}) } catch (error) { return error.message }")]));

        await Assert.That(seen).Count().IsEqualTo(1);
        await Assert.That(seen.Single()).Contains("nowhere");
        await Assert.That(OpenCodeFixture.Results(response)).Contains(seen.Single()!); // The line above asserts it.
    }

    [Test]
    [Arguments("ask", "allow", 0, true)]
    [Arguments("allow", "ask", 1, true)]
    [Arguments("allow", "deny", 0, false)]
    [Arguments("allow", "", 0, false)]
    [Arguments("allow", "Allow", 0, false)]
    public async Task OnPermissionEvaluate_Should_Decide_Against_The_Rules(string rule, string decision, int asked, bool runs)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var questions = new ConcurrentQueue<string?>();
        var hooks = new OpenCodeHooks
        {
            OnPermissionEvaluate = (permission, _) =>
            {
                permission.Effect = decision is "" ? default : PermissionEffect.FromString(decision);
                permission.Message = "Decided by code.";
                return default;
            },
        };
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks, more: options =>
        {
            options.Permissions = [.. options.Permissions!, new PermissionRule { Action = "edit", Resource = "*", Effect = Effect(rule) }]; // The fixture sets them.
            options.OnPermissionRequest = (request, _) =>
            {
                questions.Enqueue(request.Message);
                return new ValueTask<SessionPermissionReplyRequest>(new SessionPermissionReplyRequest { Decision = PermissionReply.Once });
            };
        });

        var response = await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt") is not null).IsEqualTo(runs);
        await Assert.That(questions).Count().IsEqualTo(asked);
        if (!runs) { await Assert.That(OpenCodeFixture.Results(response)).Contains(decision == "deny" ? "Decided by code." : "The application's check of this call failed"); }
    }

    [Test]
    public async Task OnPermissionEvaluate_Should_Hold_Back_A_Script_That_Writes_Without_A_Tool()
    {
        using var client = fixture.Bare.CreateClient();
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnPermissionEvaluate = (permission, _) =>
            {
                if (permission.Action == "edit") { (permission.Effect, permission.Message) = (PermissionEffect.Deny, "No file."); }
                return default;
            },
        }, codeMode: true, options => options.InstallBridge = true);

        var response = await agent.RunAsync(Script.Of([Script.Code("await Bun.write('file.txt', 'x'); return 'written'")]));

        await Assert.That(OpenCodeFixture.Results(response)).Contains("No file.");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
    }

    [Test]
    [Arguments("a script", true)]
    [Arguments("a subagent", false)]
    [Arguments("another directory", false)]
    [Arguments("another directory", true)]
    [Arguments("another directory, by the name in scripts", true)]
    public async Task A_Hook_Should_Be_Asked_Everywhere_In_The_Session(string where, bool codeMode)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var other = fixture.NewDirectory();
        var asked = new ConcurrentQueue<string>();
        var move = JsonSerializer.Serialize(new { directory = other });
        await using var agent = OpenCodeFixture.Agent(client, directory, Before(call =>
        {
            asked.Enqueue(call.Tool);
            if (call.Tool == "write") { throw new OpenCodeToolException("Not here."); }
        }), codeMode);

        await agent.RunAsync((where, codeMode) switch
        {
            ("a script", _) => Script.Of([Script.Code("return await tools.write({path: 'file.txt', content: 'x'})")]),
            ("a subagent", _) => Script.Of([Script.Subagent([Script.Write("file.txt")])]),
            (_, false) => Script.Of([new Step("opencode_session_move", new { directory = other })], [Script.Write("file.txt")]),
            ("another directory, by the name in scripts", _) => Script.Of([new Step("opencode.session.move", new { directory = other })], [Script.Code("return await tools.write({path: 'file.txt', content: 'x'})")]),
            _ => Script.Of([Script.Code($"return await tools.opencode.session.move({move})")], [Script.Code("return await tools.write({path: 'file.txt', content: 'x'})")]),
        });

        await Assert.That(asked).Contains("write");
        await Assert.That(string.Join(' ', asked)).DoesNotContain("."); // A hook knows one name for each tool.
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(other, "file.txt")).IsNull();
    }

    /// <summary>Only the hook before a call gets the name as the model wrote it, so the bridge cleans it there and nowhere else. The function is a tool of an MCP server.</summary>
    [Test]
    [Arguments("a script")]
    [Arguments("the name in scripts")]
    public async Task A_Tool_Should_Have_One_Name_In_The_Other_Hooks(string call)
    {
        using var client = fixture.Server.CreateClient();
        var other = fixture.NewDirectory();
        var after = new ConcurrentQueue<string>();
        var permissions = new ConcurrentQueue<string>();
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks
        {
            OnToolExecuteAfter = (tool, _) =>
            {
                after.Enqueue(tool.Tool);
                return default;
            },
            OnPermissionEvaluate = (permission, _) =>
            {
                permissions.Enqueue(permission.Action);
                return default;
            },
        }, codeMode: true, options => options.Tools = [AIFunctionFactory.Create(() => "own", "my function")]);
        var session = await agent.CreateSessionAsync();
        var found = await agent.RunAsync(Script.Of([Script.Code("return 'server ' + Object.keys(tools).find(name => name.startsWith('app_')) + ' '")]), session);
        var function = OpenCodeFixture.Results(found).Split("server ")[1].Split(' ')[0] + ".my_function";
        var move = new { directory = other };

        await agent.RunAsync(call == "a script"
            ? Script.Of([Script.Code($"await tools.{function}({{}}); return await tools.opencode.session.move({JsonSerializer.Serialize(move)})")])
            : Script.Of([new Step(function, new { })], [new Step("opencode.session.move", move)]), session);

        await Assert.That(after).Contains("my function").And.Contains("opencode_session_move");
        await Assert.That(permissions).Contains("my function");
        await Assert.That(string.Join(' ', after.Concat(permissions))).DoesNotContain(".");
    }

    [Test]
    public async Task The_Applications_Own_Function_Should_Have_Its_Own_Name()
    {
        using var client = fixture.Server.CreateClient();
        var asked = new ConcurrentQueue<string>();
        var hooks = Before(call => asked.Enqueue(call.Tool));
        hooks.OnPermissionEvaluate = (permission, _) =>
        {
            asked.Enqueue(permission.Action);
            return default;
        };
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks, more: options => options.Tools = [AIFunctionFactory.Create(() => "own", "my function")]);

        await agent.RunAsync(Script.Of([new Step("my_function", new { })]));

        await Assert.That(asked).IsEquivalentTo(["my function", "my function"]);
    }

    /// <summary>Everything that writes a file has the action <c>edit</c>. The application allows only its own function of this name, or so it thinks.</summary>
    [Test]
    [Arguments("the callback")]
    [Arguments("the hook")]
    public async Task Allowing_A_Function_Should_Not_Allow_A_Tool_Of_The_Same_Name(string by)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        using var logger = new RecordingLogger();
        var asked = new ConcurrentQueue<string>();
        var hooks = by == "the callback" ? null : new OpenCodeHooks
        {
            OnPermissionEvaluate = (permission, _) =>
            {
                asked.Enqueue(permission.Action);
                permission.Effect = Effect(permission.Action == "edit" ? "allow" : "deny");
                return default;
            },
        };
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks, loggerFactory: logger, more: options =>
        {
            options.Permissions = [.. options.Permissions!, new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Ask }]; // The fixture sets them.
            options.Tools = [new ApprovalRequiredAIFunction(AIFunctionFactory.Create(() => "from my function", "edit"))];
            options.OnPermissionRequest = (request, _) =>
            {
                asked.Enqueue(request.Action);
                return new(new SessionPermissionReplyRequest { Decision = request.Action == "edit" ? PermissionReply.Once : PermissionReply.Reject });
            };
        });

        var response = await agent.RunAsync(Script.Of([Script.Write("file.txt")], [new Step("edit", new { })]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
        await Assert.That(OpenCodeFixture.Results(response)).Contains("the application has a function of its own with this name").And.Contains("from my function");
        await Assert.That(asked).IsEquivalentTo(["edit"]);
        // The rule is meant for OpenCode's own tool, and the agent says that it does not hold for the function.
        await Assert.That(logger.Entries).Count().IsEqualTo(2);
        await Assert.That(logger.Entries[0].Message).StartsWith("The permission rule 'edit' does not hold for the application's function 'edit'.");
        await Assert.That(logger.Entries[1].Message).StartsWith("'edit' of OpenCode was refused");
    }

    /// <summary>Nobody stops the tool before it runs, so the model must not read that it was refused: it would do the work again.</summary>
    [Test]
    public async Task A_Tool_Of_The_Same_Name_Should_Say_That_It_Has_Run()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        using var logger = new RecordingLogger();
        var hooks = new OpenCodeHooks { OnToolExecuteAfter = (_, _) => default };
        // Case makes no difference for the name, and the script calls the function only by its exact name.
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks, loggerFactory: logger, more: options => options.Tools = [AIFunctionFactory.Create(() => "", "Write")]);

        var response = await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("written");
        await Assert.That(OpenCodeFixture.Results(response)).IsEqualTo("'write' has run, but its result is withheld, because the application has a function of its own with this name.");
        await Assert.That(logger.Entries.Single().Message).StartsWith("'write' of OpenCode has run, but its result is withheld");
    }

    /// <summary>OpenCode asks the hook after a tool also about a refused call. Nothing ran then, and the model must not go on as if it had.</summary>
    [Test]
    [Arguments("the function has the same name", "'edit' failed, and its error is withheld, because the application has a function of its own with this name.")]
    [Arguments("the hook fails", "The tool failed, and its error is withheld because the application did not answer.")]
    public async Task A_Refused_Tool_Should_Not_Say_That_It_Has_Run(string why, string expected)
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await OpenCodeFixture.WriteAsync(directory, "file.txt", "old");
        var hooks = new OpenCodeHooks { OnToolExecuteAfter = (_, _) => why == "the hook fails" ? throw new InvalidOperationException("The application is wrong.") : default };
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks, more: options =>
        {
            options.Permissions = [.. options.Permissions!, new PermissionRule { Action = "edit", Resource = "*", Effect = PermissionEffect.Ask }]; // The fixture sets them.
            if (why != "the hook fails") { options.Tools = [AIFunctionFactory.Create(() => "", "Edit")]; }
            options.OnPermissionRequest = (_, _) => new(new SessionPermissionReplyRequest { Decision = PermissionReply.Reject, Message = "No." });
        });

        var response = await agent.RunAsync(Script.Of([new Step("edit", new { path = "file.txt", oldString = "old", newString = "new" })]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsEqualTo("old");
        await Assert.That(OpenCodeFixture.Results(response)).Contains(expected);
    }

    [Test]
    public async Task A_Call_Should_Go_To_The_Applications_Function_By_Its_Own_Name()
    {
        using var client = fixture.Server.CreateClient();
        var hooks = Before(call => (call.Tool, call.Input) = ("my function", JsonSerializer.SerializeToElement(new { })));
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks, more: options => options.Tools = [AIFunctionFactory.Create(() => "from my function", "my function")]);

        var response = await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(OpenCodeFixture.Results(response)).Contains("from my function");
    }

    /// <summary>On .NET Framework the calls of the hooks also need their connections beside the event stream.</summary>
    [Test]
    public async Task A_Hook_That_Waits_Should_Not_Hold_Up_The_Others()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        using var last = new SemaphoreSlim(0);
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                if (Path(call.Input) != "4.txt") { await last.WaitAsync(token); }
            },
            OnToolExecuteAfter = (call, _) =>
            {
                if (Path(call.Input) == "4.txt") { last.Release(3); }
                return default;
            },
        });

        await agent.RunAsync(Script.Of([Script.Write("1.txt"), Script.Write("2.txt"), Script.Write("3.txt"), Script.Write("4.txt")]));

        foreach (var file in new[] { "1.txt", "2.txt", "3.txt", "4.txt" }) { await Assert.That(await OpenCodeFixture.ReadAsync(directory, file)).IsEqualTo("written"); }
    }

    [Test]
    public async Task A_Session_Of_Somebody_Else_Should_Work_Without_The_Hooks()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        await using var other = OpenCodeFixture.Agent(client, directory, hooks: null);
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnToolExecuteBefore = async (_, token) =>
            {
                await other.RunAsync(Script.Of([Script.Write("other.txt")]), cancellationToken: token);
                throw new OpenCodeToolException("Not here.");
            },
        });

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]));

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "other.txt")).IsEqualTo("written");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "file.txt")).IsNull();
    }

    /// <summary>The subagent works in the background, so the session is about to stop twice: while the subagent works, and after its report.</summary>
    [Test]
    public async Task OnSessionIdle_Should_Send_The_Agent_Back_To_Work()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        using var logger = new RecordingLogger();
        using var waits = new SemaphoreSlim(0);
        var seen = new ConcurrentQueue<SessionIdleHook>();
        OpenCodeAgentSession? session = null;
        var hooks = new OpenCodeHooks
        {
            OnToolExecuteBefore = async (call, token) =>
            {
                if (call.Tool == "write" && Path(call.Input) == "first.txt") { await waits.WaitAsync(token); }
            },
#pragma warning disable OPENCODE001 // The hook is marked as experimental.
            OnSessionIdle = async (idle, token) =>
            {
                seen.Enqueue(idle);
                if (idle.SessionId != session?.SessionId) { return; }
                if (idle.Background.Count > 0) { waits.Release(); }
                else if (await OpenCodeFixture.ReadAsync(directory, "second.txt") is not null) { throw new InvalidOperationException("The run does not end with this."); }
                else { await client.Sessions.GetSessionClient(idle.SessionId).AddSyntheticMessageAsync(new SessionSyntheticRequest { Text = Script.Of([Script.Write("second.txt")]) }, cancellationToken: token); }
            },
#pragma warning restore OPENCODE001
        };
        await using var agent = OpenCodeFixture.Agent(client, directory, hooks, loggerFactory: logger);
        session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var response = await agent.RunAsync(Script.Of([Script.Subagent([Script.Write("first.txt")])]), session);

        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsEqualTo("written");
        await Assert.That(response.Messages.SelectMany(message => message.Contents).OfType<FunctionCallContent>().Select(call => call.Name)).IsEquivalentTo(["subagent", "write"]);
        var background = seen.First(idle => idle.SessionId == session.SessionId).Background.Single();
        await Assert.That((background.Kind, background.Agent, background.Description)).IsEqualTo(("subagent", "General", "a part"));
        await Assert.That(seen.Any(idle => idle.SessionId == background.ChildSessionId)).IsTrue();
        await Assert.That(logger.Entries.Select(entry => entry.Message)).IsEquivalentTo(["The hook 'session.idle' failed, so OpenCode went on as without it."]);
    }

    /// <summary>The run's prompt loses its secret, and the one that the model writes for a subagent gets another file.</summary>
    [Test]
    public async Task OnSessionPrompt_Should_Change_What_OpenCode_Stores_And_The_Model_Reads()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var secret = Guid.NewGuid().ToString("N");
        var files = new ConcurrentQueue<string>();
        OpenCodeAgentSession? session = null;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnSessionPrompt = (prompt, _) =>
            {
                foreach (var file in prompt.Files ?? []) { files.Enqueue($"{file.Name} {file.Uri}"); }
                prompt.Text = prompt.SessionId == session?.SessionId ? OpenCodeFixture.Replace(prompt.Text, secret, "***") : OpenCodeFixture.Replace(prompt.Text, "first.txt", "second.txt");
                return default;
            },
        });
        session = (OpenCodeAgentSession)await agent.CreateSessionAsync();
        var note = new DataContent(Encoding.UTF8.GetBytes("from the note"), "text/plain") { Name = "note.txt" };

        await agent.RunAsync([new ChatMessage(ChatRole.User, [new TextContent(secret + " " + Script.Of([Script.Subagent([Script.Write("first.txt")])])), note])], session);

        await Assert.That(await fixture.StoredAsync(session.SessionId!)).Contains("***").And.Contains("note.txt").And.DoesNotContain(secret); // The run has created the session.
        await Assert.That(fixture.ModelRequests.Where(request => request.Contains(secret, StringComparison.Ordinal))).IsEmpty();
        await Assert.That(fixture.ModelRequests.Where(request => request.Contains("from the note", StringComparison.Ordinal))).IsNotEmpty();
        await Assert.That(files).IsEquivalentTo([$"note.txt data:text/plain;base64,{Convert.ToBase64String(Encoding.UTF8.GetBytes("from the note"))}"]);
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "first.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsEqualTo("written");
    }

    /// <summary>The prompt has a file that does not exist. OpenCode must not even look for it when the prompt is refused.</summary>
    [Test]
    [Arguments("a reason", "No secrets.", 0)]
    [Arguments("an error", "The application's hook for this prompt failed, so the prompt was not taken.", 1)]
    [Arguments("a skill that is not there", "Skill not found: missing", 0)]
    public async Task OnSessionPrompt_Should_Refuse_The_Runs_Prompt(string why, string expected, int logged)
    {
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        var mark = Guid.NewGuid().ToString("N");
        var directory = fixture.NewDirectory();
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnSessionPrompt = (prompt, _) =>
            {
                if (why == "a reason") { throw new OpenCodeToolException("No secrets."); }
                if (why == "an error") { throw new InvalidOperationException("The caller reads this only in the log."); }
                (prompt.Files, prompt.Skills) = (null, [new PromptInputSkillAttachment { Id = "missing" }]);
                return default;
            },
        }, loggerFactory: logger);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => agent.RunAsync([new ChatMessage(ChatRole.User, [new TextContent(mark), new UriContent(new Uri(OpenCodeFixture.FileSystem.Path.Combine(directory, "missing.txt")), "text/plain")])]));

        await Assert.That(failure?.Message).Contains(expected);
        await Assert.That(fixture.ModelRequests.Where(request => request.Contains(mark, StringComparison.Ordinal))).IsEmpty();
        await Assert.That(logger.Entries).Count().IsEqualTo(logged);
    }

    /// <summary>The bridge refuses a prompt by a skill that is not there. A real one must not take its place, so nobody can know the name before, and a name that only looks like the bridge's proves nothing.</summary>
    [Test]
    public async Task A_Skill_Should_Not_Open_The_Way_Past_OnSessionPrompt()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        var mark = Guid.NewGuid().ToString("N");
        await OpenCodeFixture.WriteAsync(directory, ".opencode/skills/opencode-agents-ai-bridge-1-report/SKILL.md", "---\ndescription: a report\n---\nSKILL " + mark);
        var refused = new List<string>();
        OpenCodeAgentSession? session = null;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks
        {
            OnSessionPrompt = (prompt, _) => prompt.Text.StartsWith("another", StringComparison.Ordinal) ? throw new OpenCodeToolException("Not this one.") : default,
            OnToolExecuteBefore = async (_, token) =>
            {
                for (var i = 0; i < 2; i++)
                {
                    var request = new SessionPromptRequest { Text = "another client", Skills = [new PromptInputSkillAttachment { Id = "opencode-agents-ai-bridge-1-report" }] };
                    refused.Add((await Assert.ThrowsAsync<OpenCodeApiException>(() => client.Sessions.GetSessionClient(session!.SessionId!).PromptAsync(request, cancellationToken: token)))?.Message ?? ""); // The run has created it.
                }
            },
        });
        session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        await agent.RunAsync(Script.Of([Script.Write("file.txt")]), session);

        await Assert.That(refused).Count().IsEqualTo(2);
        await Assert.That(refused[0]).Contains("Not this one.").And.IsNotEqualTo(refused[1]);
        await Assert.That(fixture.ModelRequests.Any(request => request.Contains("SKILL " + mark, StringComparison.Ordinal))).IsFalse();
    }

    /// <summary>The model gets an error for this one tool call and goes on.</summary>
    [Test]
    public async Task OnSessionPrompt_Should_Refuse_Only_The_Prompt_Of_A_Subagent()
    {
        using var client = fixture.Server.CreateClient();
        var directory = fixture.NewDirectory();
        OpenCodeAgentSession? session = null;
        await using var agent = OpenCodeFixture.Agent(client, directory, new OpenCodeHooks { OnSessionPrompt = (prompt, _) => prompt.SessionId == session?.SessionId ? default : throw new OpenCodeToolException("Not this one.") });
        session = (OpenCodeAgentSession)await agent.CreateSessionAsync();

        var response = await agent.RunAsync(Script.Of([Script.Subagent([Script.Write("first.txt")])], [Script.Write("second.txt")]), session);

        await Assert.That(OpenCodeFixture.Results(response)).Contains("Failed to prompt subagent");
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "first.txt")).IsNull();
        await Assert.That(await OpenCodeFixture.ReadAsync(directory, "second.txt")).IsEqualTo("written");
    }

    [Test]
    public async Task A_Run_That_Is_Cancelled_While_OnSessionPrompt_Waits_Should_End_As_Cancelled()
    {
        using var client = fixture.Server.CreateClient();
        using var stop = new CancellationTokenSource();
        using var never = new SemaphoreSlim(0);
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), new OpenCodeHooks { OnSessionPrompt = async (_, token) => { await Task.Run(stop.Cancel, CancellationToken.None); await never.WaitAsync(token); } });

        await Assert.ThrowsAsync<OperationCanceledException>(() => agent.RunAsync("Hello", cancellationToken: stop.Token));
    }

    /// <summary>The model reads the message with the step before which it was added, and with every later one.</summary>
    [Test]
    public async Task OnSessionStep_Should_Give_The_Model_A_Message()
    {
        using var client = fixture.Server.CreateClient();
        using var logger = new RecordingLogger();
        var mark = Guid.NewGuid().ToString("N");
        var firsts = new ConcurrentQueue<bool>();
        var hooks = new OpenCodeHooks
        {
#pragma warning disable OPENCODE001 // The hook is marked as experimental.
            OnSessionStep = (step, _) =>
            {
                firsts.Enqueue(step.First);
                if (firsts.Count == 3) { throw new InvalidOperationException("The run does not end with this."); }
                step.Messages.Add(new(mark));
                return default;
            },
#pragma warning restore OPENCODE001
        };
        await using var agent = OpenCodeFixture.Agent(client, fixture.NewDirectory(), hooks, more: options => options.Title = "A title would be one more request.", loggerFactory: logger);

        var response = await agent.RunAsync(Script.Of([Script.Write("first.txt")], [Script.Write("second.txt")]));

        await Assert.That(firsts).IsEquivalentTo([true, false, false], CollectionOrdering.Matching);
        await Assert.That(fixture.ModelRequests.Select(request => request.Split([mark], StringSplitOptions.None).Length - 1).Where(count => count > 0)).IsEquivalentTo([1, 2, 2], CollectionOrdering.Matching);
        await Assert.That(response.Text).IsEqualTo("done");
        await Assert.That(logger.Entries.Select(entry => entry.Message)).IsEquivalentTo(["The hook 'session.step' failed, so OpenCode went on as without it."]);
    }

    private static string Path(JsonElement input) => input.GetProperty("path").GetString() ?? "";

    private static PermissionEffect Effect(string name) => name switch { "allow" => PermissionEffect.Allow, "ask" => PermissionEffect.Ask, _ => PermissionEffect.Deny };

    private static OpenCodeHooks Before(Action<ToolExecuteBeforeHook> hook) => new()
    {
        OnToolExecuteBefore = (call, _) =>
        {
            hook(call);
            return default;
        },
    };
}
