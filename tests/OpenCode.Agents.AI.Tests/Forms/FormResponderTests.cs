using System.Text.Json;
using NSubstitute;
using OpenCode.Agents.AI.Forms;
using OpenCode.Agents.AI.Internal.Threading;
using OpenCode.Agents.AI.Tests.Support;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Forms;

public sealed class FormResponderTests
{
    private const string Directory = "test-directory";

    private static readonly SessionFormReplyRequest Answer = new() { Answer = new Dictionary<string, FormValue>(StringComparer.Ordinal) { ["city"] = FormValue.FromText("Ankara") } };

    private readonly FakeOpenCode _fake = new();
    private readonly List<string> _asked = [];

    [Test]
    [Arguments(FakeOpenCode.SessionId)]
    [Arguments("ses_child")]
    public async Task RespondAsync_Should_Send_The_Callbacks_Answer_Once(string sessionId)
    {
        _fake.AddSession("ses_child", FakeOpenCode.SessionId);
        var session = _fake.Sessions.GetSessionClient(sessionId);
        var responder = Responder(Answer);
        var form = TurnEvents.Form("frm_1", question: true, sessionId);

        await responder.RespondAsync(form, Directory, CancellationToken.None);
        await responder.RespondAsync(form, Directory, CancellationToken.None);

        await Assert.That(_asked).IsEquivalentTo(["frm_1"]);
        await session.Received(1).ReplyToFormAsync("frm_1", Answer, OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
        await session.DidNotReceive().CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(true, FormResponder.QuestionUnansweredMessage)]
    [Arguments(false, null)]
    public async Task RespondAsync_Should_Cancel_The_Form_And_Go_On_When_Nobody_Answers(bool question, string? message)
    {
        var responder = Responder(reply: null);

        await responder.RespondAsync(TurnEvents.Form("frm_1", question), Directory, CancellationToken.None);

        await _fake.Session.Received(1).CancelFormAsync("frm_1", Arg.Is<SessionFormCancelRequest?>(request => (request == null ? null : request.Message) == message),
            OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RespondAsync_Should_Cancel_The_Form_And_Fail_With_OpenCodes_Text_When_The_Answer_Is_Refused(bool cancelFails)
    {
        using var cancellation = new CancellationTokenSource();
        if (cancelFails)
        {
            _fake.Session.CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
                .Returns(new SessionFormCancelResponse { Status = 500, IsError = true });
        }

        _fake.Session.ReplyToFormAsync("frm_1", Answer, Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionFormReplyResponse { Status = 400, IsError = true, Error = new FormInvalidAnswerError { Id = "frm_1", Message = "Expected email for form field: city" } });
        var responder = Responder(Answer);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await responder.RespondAsync(TurnEvents.Form("frm_1", question: true), Directory, cancellation.Token));

        await Assert.That(failure?.Message).IsEqualTo("OpenCode refused the answer to the form 'Which one?': Expected email for form field: city");
        await _fake.Session.Received(1).CancelFormAsync("frm_1", null, OpenCodeRequestOptions.NoThrow, Arg.Is<CancellationToken>(token => token != cancellation.Token));
    }

    [Test]
    [Arguments(false)]
    [Arguments(true)]
    public async Task RespondAsync_Should_Cancel_The_Form_And_Rethrow_When_The_Callback_Gives_No_Answer(bool cancelled)
    {
        using var cancellation = new CancellationTokenSource();
        var failure = new InvalidOperationException("callback failed");
        var responder = _fake.Forms(async (_, token) =>
        {
            if (!cancelled) { throw failure; }
            await cancellation.CancelOnWorkerAsync();
            using var never = new SemaphoreSlim(0);
            await never.WaitAsync(token);
            return Answer;
        });

        var respond = async () => await responder.RespondAsync(TurnEvents.Form("frm_1", question: true), Directory, cancellation.Token);

        if (cancelled) { await Assert.That((await Assert.ThrowsAsync<OperationCanceledException>(respond))?.CancellationToken).IsEqualTo(cancellation.Token); }
        else { await Assert.That(await Assert.ThrowsAsync<InvalidOperationException>(respond)).IsSameReferenceAs(failure); }
        await _fake.Session.Received(1).CancelFormAsync("frm_1", null, OpenCodeRequestOptions.NoThrow, Arg.Is<CancellationToken>(token => !token.IsCancellationRequested));
    }

    [Test]
    public async Task RespondAsync_Should_Not_Ask_About_A_Form_That_Is_Settled()
    {
        _fake.Session.GetFormAsync("frm_1", Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionFormResponse { Status = 200, Form = FakeOpenCode.FormDetail("frm_1", FakeOpenCode.SessionId, new FormStateCancelled()) });
        var responder = Responder(Answer);

        await responder.RespondAsync(TurnEvents.Form("frm_1", question: true), Directory, CancellationToken.None);

        await Assert.That(_asked).IsEmpty();
        await _fake.Session.DidNotReceive().ReplyToFormAsync(Arg.Any<string>(), Arg.Any<SessionFormReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    [Arguments("the server's tool", true)]
    [Arguments("the server's tool in a subagent", true)]
    [Arguments("a script that calls the server", true)]
    [Arguments("a script whose call OpenCode tells late", true)]
    [Arguments("a script that calls the server after the question", false)]
    [Arguments("a script whose call OpenCode tells after the user has answered", false)]
    [Arguments("a script that calls another server", false)]
    [Arguments("a script whose call has ended", false)]
    [Arguments("a tool that a longer name fits, too", true)]
    [Arguments("a tool that a longer name fits, too, and another session calls the server", false)]
    [Arguments("the tool of the longer name, and another session calls it", true)]
    [Arguments("a script in the background", true)]
    [Arguments("another server's tool", false)]
    [Arguments("a finished tool", false)]
    [Arguments("the server's tool in another directory", false)]
    [Arguments("a script in the background in another directory", false)]
    [Arguments("the server's tool in a session that is deleted before its lookup", false)]
    [Arguments("the server's tool in a session that is deleted before its messages are read", false)]
    [Arguments("another session", false)]
    [Arguments("no callback", false)]
    public async Task RespondAsync_Should_Answer_An_Mcp_Servers_Form_Only_While_The_Run_Can_Have_Caused_It(string running, bool answered)
    {
        var global = _fake.AddSession("global", parentId: null);
        var caller = running switch { "the server's tool in a subagent" => "ses_child", "another session" => "ses_other", _ => FakeOpenCode.SessionId };
        if (caller != FakeOpenCode.SessionId) { _fake.AddSession(caller, caller == "ses_child" ? FakeOpenCode.SessionId : null); }
        if (running.StartsWith("a script in the background", StringComparison.Ordinal)) { _fake.Scripts(TurnEvents.CodeModeJob("job_1", FakeOpenCode.SessionId, started: 1)); }
        else { _fake.Active(new Dictionary<string, SessionActive>(StringComparer.Ordinal) { [caller] = new SessionActive { Type = "busy" } }); }
        var name = running switch { "another server's tool" => "my_docs2_ask", _ when running.Contains(" longer name", StringComparison.Ordinal) => "my_docs_internal_ask", _ when running.StartsWith("a script", StringComparison.Ordinal) => "execute", _ => "my_docs_ask" };
        _fake.McpStatuses([new McpServer { Name = "my docs", Status = new McpStatusConnected() }, new McpServer { Name = "my docs internal", Status = new McpStatusConnected() }]);
        var input = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var tool = running == "a script that calls another server" ? "my_docs_internal.ask" : "my_docs.ask";
        var status = running == "a script whose call has ended" ? "completed" : "running";
        var calls = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["toolCalls"] = JsonSerializer.SerializeToElement(new[] { new { tool, status } }) };
        var metadata = name == "execute" ? calls : input;
        ISessionMessageToolState state = running == "a finished tool" ? new SessionMessageToolStateCompleted { Input = input, Content = [] } : new SessionMessageToolStateRunning { Input = input, Metadata = metadata };
        _fake.Stored(caller, [TurnEvents.StoredAssistant("a", [TurnEvents.StoredTool("c1", name, state)])]);
        var late = running.Contains(" tells ", StringComparison.Ordinal) || running.EndsWith("after the question", StringComparison.Ordinal);
        if (late) { _fake.Stored(caller, [TurnEvents.StoredAssistant("a", [TurnEvents.StoredTool("c1", name, new SessionMessageToolStateRunning { Input = input, Metadata = input })])]); }

        if (running.Contains("another session calls", StringComparison.Ordinal))
        {
            _fake.AddSession("ses_other", parentId: null);
            _fake.Active(new Dictionary<string, SessionActive>(StringComparer.Ordinal) { [caller] = new SessionActive { Type = "busy" }, ["ses_other"] = new SessionActive { Type = "busy" } });
            _fake.Stored("ses_other", [TurnEvents.StoredAssistant("a", [TurnEvents.StoredTool("c2", name, state)])]);
        }

        var server = running.StartsWith("the tool of the longer name", StringComparison.Ordinal) ? "my docs internal" : "my docs";
        var form = TurnEvents.Form("frm_1", question: false, "global") with { Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["server"] = JsonSerializer.SerializeToElement(server) } };
        using var log = new RecordingLogger();
        var responder = running == "no callback" ? _fake.Forms(onFormRequest: null) : Responder(Answer, log);

        // Only a request that does not throw gets the error as an answer from the SDK.
        var gone = new SessionNotFoundError { SessionId = FakeOpenCode.SessionId, Message = "gone" };
        if (running.EndsWith("before its lookup", StringComparison.Ordinal))
        {
            _fake.Session.GetAsync(OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>()).Returns(new SessionResponse { Status = 404, IsError = true, Session = null!, Error = gone });
        }

        if (running.EndsWith("before its messages are read", StringComparison.Ordinal))
        {
            _fake.Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>())
                .Returns(new SessionMessageListResponse { Status = 404, IsError = true, Messages = null!, Cursor = null!, Error = gone });
        }

        await responder.RespondAsync(form, running.EndsWith("another directory", StringComparison.Ordinal) ? "elsewhere" : Directory, CancellationToken.None);
        if (late)
        {
            if (running.EndsWith("after the question", StringComparison.Ordinal)) { await responder.LookAgainAsync("c1", CancellationToken.None); }
            if (running.EndsWith("has answered", StringComparison.Ordinal)) { responder.Forget("frm_1"); }
            _fake.Stored(caller, [TurnEvents.StoredAssistant("a", [TurnEvents.StoredTool("c1", name, state)])]);
            await responder.LookAgainAsync("c1", CancellationToken.None);
        }

        await Assert.That(_asked.Count).IsEqualTo(answered ? 1 : 0);
        await Assert.That(log.Entries.Count(entry => entry.Message.Contains("belong to 'my docs' or to 'my docs internal'", StringComparison.Ordinal))).IsEqualTo(running.EndsWith("too, and another session calls the server", StringComparison.Ordinal) ? 1 : 0);
        if (!answered) { await global.DidNotReceive().ReplyToFormAsync(Arg.Any<string>(), Arg.Any<SessionFormReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()); }
        await global.Received(answered ? 1 : 0).ReplyToFormAsync("frm_1", Answer,
            Arg.Is<OpenCodeRequestOptions>(options => options.ErrorBehavior == ErrorBehavior.NoThrow && options.Location!.Directory == Directory), Arg.Any<CancellationToken>());
        await global.DidNotReceive().CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());
    }

    [Test]
    public async Task RespondAsync_Should_Fail_When_It_Cannot_Find_Out_Whether_The_Run_Caused_The_Form()
    {
        _fake.Active(new Dictionary<string, SessionActive>(StringComparer.Ordinal) { [FakeOpenCode.SessionId] = new SessionActive { Type = "busy" } });
        _fake.Session.GetAsync(OpenCodeRequestOptions.NoThrow, Arg.Any<CancellationToken>()).Returns(new SessionResponse { Status = 500, IsError = true, Session = null! });
        var form = TurnEvents.Form("frm_1", question: false, "global") with { Metadata = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["server"] = JsonSerializer.SerializeToElement("docs") } };

        var failure = await Assert.ThrowsAsync<OpenCodeApiException>(async () => await Responder(Answer).RespondAsync(form, Directory, CancellationToken.None));

        await Assert.That(failure?.Status).IsEqualTo(500);
    }

    private FormResponder Responder(SessionFormReplyRequest? reply, RecordingLogger? log = null) => _fake.Forms((form, _) => { _asked.Add(form.Id); return new(reply); }, log);
}
