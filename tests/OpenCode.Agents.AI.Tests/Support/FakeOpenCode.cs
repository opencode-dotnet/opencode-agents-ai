using System.Threading.Channels;
using NSubstitute;
using OpenCode.Sdk;
using OpenCode.Sdk.Models;

namespace OpenCode.Agents.AI.Tests.Support;

internal sealed class FakeOpenCode
{
    public const string SessionId = "ses_test";
    public const string DefaultServerVersion = "2.3.0";

    private readonly Channel<IEvent> _bus = Channel.CreateUnbounded<IEvent>();
    private readonly Dictionary<string, string> _prompts = new(StringComparer.Ordinal);
    private readonly Channel<EventConnectionState> _connection = Channel.CreateUnbounded<EventConnectionState>();

    public FakeOpenCode()
    {
        Client = Substitute.For<OpenCodeClient>();
        Sessions = Substitute.For<SessionsClient>();
        Session = AddSession(SessionId, parentId: null);
        var events = Substitute.For<EventsClient>();
        Client.Sessions.Returns(Sessions);
        Client.Events.Returns(events);
        Server = Substitute.For<ServerClient>();
        Client.Server.Returns(Server);
        Server.GetInfoAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>()).Returns(ServerInfo(DefaultServerVersion));
        Permissions = Substitute.For<PermissionsClient>();
        Client.Permissions.Returns(Permissions);
        Permissions.ListRequestsAsync(Arg.Any<PermissionRequestListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new PermissionRequestListResponse { Status = 200, Requests = [], Location = new LocationPublicRef { Directory = "test-directory" } });
        Shells = Substitute.For<ShellsClient>();
        Client.Shells.Returns(Shells);
        AddShell("shell_test");
#pragma warning disable OPENCODE001 // OpenCodeClient.Experimental and ExperimentalClient expose the SDK's experimental mocking seam.
        Experimental = Substitute.For<ExperimentalClient>();
        Client.Experimental.Returns(Experimental);
        Experimental.ListJobsAsync(Arg.Any<ExperimentalJobListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalJobListResponse { Status = 200, Jobs = [] });
        Experimental.WaitForSessionAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalSessionWaitResponse { Status = 204 });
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
        events.WatchConnectionAsync(Arg.Any<CancellationToken>()).Returns(call => _connection.Reader.ReadAllAsync(call.Arg<CancellationToken>()));
        Emit(TurnEvents.Connected());
        OnPrompt(request => [TurnEvents.Delivered(PromptId(request)), TurnEvents.Succeeded()]);
    }

    public OpenCodeClient Client { get; }

    public SessionsClient Sessions { get; }

    public SessionClient Session { get; }

    public ServerClient Server { get; }

    public ShellsClient Shells { get; }

    public PermissionsClient Permissions { get; }

    public ShellClient AddShell(string shellId)
    {
        var client = Substitute.For<ShellClient>();
        Shells.GetShellClient(shellId).Returns(client);
        client.RemoveAsync(Arg.Any<ShellRemoveRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ShellRemoveResponse { Status = 204 });
        return client;
    }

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
        client.ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionPermissionListResponse { Status = 200, Requests = [] });
        client.ListInboxAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInboxListResponse { Status = 200, Inbox = [] });
        client.ListMessagesAsync(Arg.Any<SessionMessageListRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(_ => StoredMessages(sessionId));
        client.CancelInboxAsync(Arg.Any<string>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInboxCancelResponse { Status = 204 });
        client.InterruptAsync(Arg.Any<SessionInterruptRequest>(), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionInterruptResponse { Status = 200, Interrupt = new SessionInterruptOutcome { Interrupted = true } });
        return client;
    }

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
                StoredTurn(PromptId(request), sessionId);
                foreach (var item in turn(request))
                {
                    writer.TryWrite(item);
                }

                return new SessionPromptResponse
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
            });
    }

    /// <summary>Stores a prompt whose turn ended without content, so a run's read of the stored messages adds nothing.</summary>
    public void StoredTurn(string promptId, string sessionId = SessionId) => _prompts[sessionId] = promptId;

    private SessionMessageListResponse StoredMessages(string sessionId) => new()
    {
        Status = 200,
        Messages = _prompts.TryGetValue(sessionId, out var promptId)
            ? [TurnEvents.StoredIdle("idle_stored", SessionMessageIdleOutcome.Succeeded), TurnEvents.StoredUser(promptId)] : [],
        Cursor = new ListCursor(),
    };

    public void ConnectionFailed(int attempt, Exception? error) =>
        _connection.Writer.TryWrite(new EventConnectionState(EventConnectionStatus.Reconnecting, attempt, error));

    public void Emit(IEvent @event) => _bus.Writer.TryWrite(@event);

    public void EndBus() => _bus.Writer.TryComplete();

    public void FailBus(Exception failure) => _bus.Writer.TryComplete(failure);

    public void PendingPermissions(string sessionId, IReadOnlyList<PermissionRequest> requests) =>
        Sessions.GetSessionClient(sessionId).ListRequestsAsync(Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new SessionPermissionListResponse { Status = 200, Requests = requests });

#pragma warning disable OPENCODE001 // ExperimentalClient.ListJobsAsync, its request and response arrange the job snapshot.
    public void Jobs(IReadOnlyList<IJobInfo> jobs, string? sessionId = null) =>
        Experimental.ListJobsAsync(Arg.Is<ExperimentalJobListRequest>(request => sessionId == null
            || (request.SessionId == sessionId && request.Descendants == true)), Arg.Any<OpenCodeRequestOptions>(), Arg.Any<CancellationToken>())
            .Returns(new ExperimentalJobListResponse { Status = 200, Jobs = jobs });
#pragma warning restore OPENCODE001 // Experimental job snapshot arrangement ends here.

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

    public static ServerInfoResponse ServerInfo(string version) => new()
    {
        Status = 200,
        ServerInfo = new ServerInfo
        {
            Version = version,
            Pid = 1,
            Urls = [],
            Paths = new ServerInfoPaths { Tmp = "test-tmp" },
        },
    };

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
