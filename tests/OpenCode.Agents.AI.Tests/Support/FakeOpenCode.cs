using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using OpenCode.Agents.AI.Forms;
using OpenCode.Agents.AI.Permissions;
using OpenCode.Agents.AI.Turns;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Support;

internal sealed class FakeOpenCode
{
    public const string SessionId = "ses_test";

    private readonly Channel<IEvent> _bus = Channel.CreateUnbounded<IEvent>();
    private readonly Dictionary<string, IReadOnlyList<ISessionMessageInfo>> _stored = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, IReadOnlyList<FormInfo>> _forms = [with(StringComparer.Ordinal)];
    private IReadOnlyList<FormInfo> _locationForms = [];
    private readonly Channel<(EventConnectionState State, TaskCompletionSource<bool> Seen)> _connection = Channel.CreateUnbounded<(EventConnectionState, TaskCompletionSource<bool>)>();

    public FakeOpenCode()
    {
        Client = Substitute.For<OpenCodeClient>();
        Sessions = Substitute.For<SessionsClient>();
        Session = AddSession(SessionId, parentId: null);
        var events = Substitute.For<EventsClient>();
        Client.Sessions.Returns(Sessions);
        Client.Events.Returns(events);
        Permissions = Substitute.For<PermissionsClient>();
        Client.Permissions.Returns(Permissions);
        Permissions.ListRequestsAsync(Arg.Any<PermissionRequestListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new PermissionRequestListResponse { Status = 200, Requests = [], Location = new LocationPublicRef { Directory = "test-directory" } });
        Client.Server.Returns(Substitute.For<ServerClient>());
        Version("2.6.7");
        McpServers = Substitute.For<McpServersClient>();
        Client.McpServers.Returns(McpServers);
        McpStatuses([]);
        var forms = Substitute.For<FormsClient>();
        Client.Forms.Returns(forms);
        forms.ListFormsAsync(Arg.Any<FormListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => new FormListResponse { Status = 200, Forms = _locationForms, Location = new LocationPublicRef { Directory = "test-directory" } });
#pragma warning disable OPENCODE001 // OpenCodeClient.Experimental and ExperimentalClient expose the SDK's experimental mocking seam.
        Experimental = Substitute.For<ExperimentalClient>();
        Client.Experimental.Returns(Experimental);
        Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalJobListResponse { Status = 200, Jobs = [] });
        Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalSessionWaitResponse { Status = 204 });
        Experimental.CancelJobAsync(Arg.Any<string>(), Arg.Any<ExperimentalJobCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalJobCancelResponse { Status = 204 });
        Experimental.SetSessionInstructionsEntryAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<ExperimentalSessionInstructionsEntryPutRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalSessionInstructionsEntryPutResponse { Status = 204 });
        Experimental.AddMcpServerAsync(Arg.Any<string>(), Arg.Any<ExperimentalMcpAddRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalMcpAddResponse { Status = 204 });
#pragma warning restore OPENCODE001 // OpenCodeClient.Experimental and ExperimentalClient arrangement ends here.
        Active(new Dictionary<string, SessionActive>(StringComparer.Ordinal));
        Sessions.CreateSessionAsync(Arg.Any<SessionCreateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionCreateResponse
            {
                Status = 200,
                Session = SessionInfo(SessionId, parentId: null),
            });
        events.SubscribeAsync(Arg.Any<EventSubscribeRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => _bus.Reader.ReadAllAsync(call.Arg<CancellationToken>()));
        events.WatchConnectionAsync(Arg.Any<CancellationToken>()).Returns(call => WatchConnectionAsync(call.Arg<CancellationToken>()));
        Emit(TurnEvents.Connected());
        OnPrompt(request => [TurnEvents.Delivered(PromptId(request)), TurnEvents.Succeeded()]);
    }

    public OpenCodeClient Client { get; }

    public SessionsClient Sessions { get; }

    public SessionClient Session { get; }

    public PermissionsClient Permissions { get; }

    public McpServersClient McpServers { get; }

#pragma warning disable OPENCODE001 // ExperimentalClient is the documented experimental test seam.
    public ExperimentalClient Experimental { get; }
#pragma warning restore OPENCODE001 // ExperimentalClient property declaration ends here.

    public SessionClient AddSession(string sessionId, string? parentId, string directory = "test-directory")
    {
        var client = Substitute.For<SessionClient>();
        Sessions.GetSessionClient(sessionId).Returns(client);
        client.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionResponse { Status = 200, Session = SessionInfo(sessionId, parentId, directory) });
        client.ReplyToPermissionAsync(Arg.Any<string>(), Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionPermissionReplyResponse { Status = 204 });
        client.GetPermissionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => new SessionPermissionResponse { Status = 200, Permission = TurnEvents.PendingPermission(call.Arg<string>(), sessionId) });
        client.ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionPermissionListResponse { Status = 200, Requests = [] });
        client.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInboxListResponse { Status = 200, Inbox = [] });
        client.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => StoredMessages(sessionId));
        // The SDK's own paging over the listed pages.
        client.When(session => session.EnumerateMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())).CallBase();
        client.GetMessageAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => Task.FromException<SessionMessageResponse>(new OpenCodeApiException("not found", 404, null, null)));
        client.ListFormsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => new SessionFormListResponse { Status = 200, Forms = _forms.GetValueOrDefault(sessionId, []) });
        client.CancelFormAsync(Arg.Any<string>(), Arg.Any<SessionFormCancelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionFormCancelResponse { Status = 204 });
        client.GetFormAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call => new SessionFormResponse { Status = 200, Form = FormDetail(call.Arg<string>(), sessionId, new FormStatePending()) });
        client.ReplyToFormAsync(Arg.Any<string>(), Arg.Any<SessionFormReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionFormReplyResponse { Status = 204 });
        client.CancelInboxAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInboxCancelResponse { Status = 204 });
        client.UpdateAsync(Arg.Any<SessionUpdateRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionUpdateResponse { Status = 204 });
        client.MoveAsync(Arg.Any<SessionMoveRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionMoveResponse { Status = 204 });
        client.SwitchAgentAsync(Arg.Any<SessionSwitchAgentRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionSwitchAgentResponse { Status = 204 });
        client.SwitchModelAsync(Arg.Any<SessionSwitchModelRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionSwitchModelResponse { Status = 204 });
        client.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInterruptResponse { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } });
        return client;
    }

    public PermissionResponder Responder(Func<PermissionRequest, CancellationToken, ValueTask<SessionPermissionReplyRequest>>? onPermissionRequest, ILogger? logger = null) =>
        new(Sessions, SessionId, new SessionOwnership(Sessions, SessionId), onPermissionRequest, Callback(logger));

    public FormResponder Forms(Func<FormInfo, CancellationToken, ValueTask<SessionFormReplyRequest?>>? onFormRequest = null, ILogger? logger = null)
    {
        var ownership = new SessionOwnership(Sessions, SessionId);
        return new(Client, SessionId, ownership, new FormOrigin(Client, SessionId, ownership, logger ?? NullLogger.Instance), onFormRequest, Callback(logger: null), NullLogger.Instance);
    }

    public static FormDetail FormDetail(string id, string sessionId, IFormState state) => new() { Id = id, SessionId = sessionId, Title = "Which one?", Fields = [], State = state };

    private static CallerCallback Callback(ILogger? logger) => new(TimeSpan.FromHours(1), logger ?? NullLogger.Instance);

    /// <summary>Somebody has moved the run's session.</summary>
    public void Relocate(string directory) => Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
        .Returns(new SessionResponse { Status = 200, Session = SessionInfo(SessionId, parentId: null, directory) });

    public void DeleteSession(string sessionId) =>
        Sessions.GetSessionClient(sessionId).GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<SessionResponse>(new OpenCodeApiException("not found", 404, error: null, rawBody: null)));

    /// <summary>What the server answers for every directory that somebody asks for.</summary>
    public void Location(string directory, string projectId) =>
        Client.GetLocationAsync(Arg.Any<LocationRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(new LocationResponse
        {
            Status = 200,
            ResolvedLocation = new LocationPublicInfo { Directory = directory, Project = new LocationPublicInfoProject { Id = projectId, Directory = directory, Canonical = directory } },
        });

    public void Version(string version) => Client.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
        .Returns(new ServerInfoResponse { Status = 200, ServerInfo = new ServerInfo { Version = version, Pid = 1, Urls = [], Paths = new ServerInfoPaths { Tmp = "" } } });

    public void NoVersion(OpenCodeException error) => Client.Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(Task.FromException<ServerInfoResponse>(error));

    public void McpStatuses(IReadOnlyList<McpServer> servers) =>
        McpServers.ListMcpServersAsync(Arg.Any<McpListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new McpListResponse { Status = 200, McpServers = servers, Location = new LocationPublicRef { Directory = "test-directory" } });

    public void PendingForm(FormInfo form) => _forms[form.SessionId] = [form];

    public void PendingLocationForm(FormInfo form) => _locationForms = [form];

    public Task ReceivedNoInterruptAsync() =>
        Session.DidNotReceive().InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>());

    public void OnPrompt(Func<SessionPromptRequest, IEnumerable<IEvent>> turn) => OnPrompt(turn, admittedAt: 1);

    public void OnPrompt(Func<SessionPromptRequest, IEnumerable<IEvent>> turn, double admittedAt,
        string sessionId = SessionId, ChannelWriter<IEvent>? events = null)
    {
        var session = sessionId == SessionId ? Session : Sessions.GetSessionClient(sessionId);
        var writer = events ?? _bus.Writer;
        session.PromptAsync(Arg.Any<SessionPromptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                var request = call.Arg<SessionPromptRequest>();
                var sent = new List<IEvent>();
                foreach (var item in turn(request))
                {
                    sent.Add(item);
                    writer.TryWrite(item);
                }

                // The run reads the stored messages only after this answer.
                StoreTurn(PromptId(request), sessionId, sent);
                return Admission(request, admittedAt, sessionId);
            });
    }

    /// <summary>Answers the prompt with a delivery, a text and the turn's end, and returns these events once they are sent.</summary>
    public IReadOnlyList<IEvent> OnPromptAnswer(ChannelWriter<IEvent>? events = null)
    {
        var sent = new List<IEvent>();
        OnPrompt(prompt =>
        {
            sent.AddRange([TurnEvents.Delivered(prompt.Id.Value!), TurnEvents.Text("original"), TurnEvents.Succeeded()]);
            return sent;
        }, admittedAt: 1, events: events);
        return sent;
    }

    public static SessionPromptResponse Admission(SessionPromptRequest request, double admittedAt = 1, string sessionId = SessionId) => new()
    {
        Status = 200,
        Prompt = new SessionInboxUser
        {
            Id = PromptId(request),
            SessionId = sessionId,
            Time = new SessionInboxUserTime { Created = admittedAt },
            Payload = new SessionInboxUserPayload { Text = request.Text },
            Delivery = SessionInboxDelivery.Queue,
        },
    };

    /// <summary>Stores the prompt's turn as ended, without content.</summary>
    public void StoredTurn(string promptId) => StoreTurn(promptId, SessionId, []);

    /// <summary>
    /// Stores the prompt's turn as ended, with the text and the reasoning that its events carry: a server never stores a turn's end
    /// without them. The end is always a success; a test that needs another one lists its own messages.
    /// </summary>
    private void StoreTurn(string promptId, string sessionId, List<IEvent> sent)
    {
        var delivery = sent.FindIndex(item => item is SessionInboxDelivered delivered && delivered.Data.InboxId == promptId);
        _stored[sessionId] =
        [
            TurnEvents.StoredIdle("idle_stored", SessionMessageIdleOutcome.Succeeded),
            .. TurnEvents.StoredAssistants(sent.Skip(delivery + 1), sessionId).Reverse(),
            TurnEvents.StoredUser(promptId),
        ];
    }

    public void Stored(string sessionId, IReadOnlyList<ISessionMessageInfo> messages) => _stored[sessionId] = [.. messages];

    private SessionMessageListResponse StoredMessages(string sessionId) => new()
    {
        Status = 200,
        Messages = _stored.GetValueOrDefault(sessionId, []),
        Cursor = new ListCursor(),
    };

    /// <summary>Completes when the run has seen the failed attempt and watches on.</summary>
    public Task ConnectionFailedAsync(int attempt, Exception? error)
    {
        var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        _connection.Writer.TryWrite((new EventConnectionState(EventConnectionStatus.Reconnecting, attempt, error), seen));
        return seen.Task;
    }

    private async IAsyncEnumerable<EventConnectionState> WatchConnectionAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var (state, seen) in _connection.Reader.ReadAllAsync(cancellationToken))
        {
            yield return state;
            seen.TrySetResult(true);
        }
    }

    public void Emit(IEvent @event) => _bus.Writer.TryWrite(@event);

    public void EndBus() => _bus.Writer.TryComplete();

    public void FailBus(Exception failure) => _bus.Writer.TryComplete(failure);

    public void PendingPermissions(string sessionId, IReadOnlyList<PermissionRequest> requests) =>
        Sessions.GetSessionClient(sessionId).ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionPermissionListResponse { Status = 200, Requests = requests });

#pragma warning disable OPENCODE001 // ExperimentalClient.ListJobsAsync, its request and response arrange the job snapshot.
    /// <summary>Asks again for every request.</summary>
    public void Jobs(Func<IReadOnlyList<IJobInfo>> list) =>
        Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ExperimentalJobListResponse { Status = 200, Jobs = list() });

    public void Jobs(IReadOnlyList<IJobInfo> jobs, string? sessionId = null) =>
        Experimental.ListJobsAsync(Arg.Is<ExperimentalJobListRequest>(request => sessionId == null
            || (request.SessionId == sessionId && request.Descendants == true)), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalJobListResponse { Status = 200, Jobs = jobs });

    /// <summary>The scripts that the server finds when it is asked for the running ones of the run's sessions.</summary>
    public void Scripts(params IReadOnlyList<IJobInfo> scripts) =>
        Experimental.ListJobsAsync(Arg.Is<ExperimentalJobListRequest>(request => request.SessionId == SessionId && request.Descendants == true
            && request.Kind == JobKind.Codemode && request.Status == JobStatus.Running), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalJobListResponse { Status = 200, Jobs = scripts });
#pragma warning restore OPENCODE001 // Experimental job snapshot arrangement ends here.

#pragma warning disable OPENCODE001 // The SDK marks its read of a session's prompt as experimental.
    public static ExperimentalSessionContextUsageResponse ContextUsage(IEnumerable<string> tools) => new()
    {
        Status = 200,
        SessionContextUsage = new SessionContextUsageInfo
        {
            SessionId = SessionId,
            ThroughSeq = 0,
            Compacted = false,
            CompactionCount = 0,
            EstimatedTotal = 0,
            Window = null!, // Nothing here reads the sizes.
            Cache = null!,
            Media = null!,
            Prompt = new SessionContextUsagePrompt
            {
                Source = tools.Any() ? SessionContextUsagePromptSource.Live : SessionContextUsagePromptSource.Estimated, // As before the server has used the directory.
                System = [],
                Tools = [.. tools.Select(name => new SessionContextUsagePromptPart { Label = name, Source = "tool/" + name, Chars = 1, Tokens = 1 })],
            },
            Buckets = [],
            Steps = [],
        },
    };
#pragma warning restore OPENCODE001

    public void Active(IReadOnlyDictionary<string, SessionActive> active) =>
        Sessions.GetActiveAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionActiveResponse { Status = 200, Active = active });

    public void TraceRootLocation(ICollection<string> trace) =>
        Session.GetAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            trace.Add("get-root-location");
            return new SessionResponse { Status = 200, Session = SessionInfo(SessionId, parentId: null) };
        });

    public void TracePermissionReply(string requestId, ICollection<string> trace) =>
        Session.ReplyToPermissionAsync(requestId, Arg.Any<SessionPermissionReplyRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => { trace.Add("owned-reply"); return new SessionPermissionReplyResponse { Status = 204 }; });

    public void TraceStoredMessages(ICollection<string> trace, Func<SessionMessageListResponse> snapshot) =>
        Session.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            trace.Add("messages");
            return snapshot();
        });

    private static string PromptId(SessionPromptRequest request) =>
        request.Id.Value ?? throw new InvalidOperationException("The prompt must provide its id.");

    internal static SessionInfo SessionInfo(string sessionId, string? parentId, string directory = "test-directory") => new()
    {
        Id = sessionId,
        ParentId = parentId,
        ProjectId = "project_test",
        Cost = 0,
        Tokens = new TokenUsageInfo
        {
            Input = 0,
            Output = 0,
            Reasoning = 0,
            Cache = new TokenUsageInfoCache { Read = 0, Write = 0 },
        },
        Time = new SessionInfoTime { Created = 1, Updated = 1 },
        Location = new LocationPublicRef { Directory = directory },
    };
}
