# Agent Integration Architecture

Date: 2026-12-20

Canonical current rules for the agent contract, session ownership, the harness and orchestration
boundary, dependencies, and upstream parity. Projects and packaging live in
`platform-and-packaging.md`. This document states the decided contract; which parts are
implemented is operational state in `../ROADMAP.md`.

## Integration contract

`OpenCodeAgent` derives from MAF's `AIAgent`, so one OpenCode coding session can be a node in an
MAF workflow. `HarnessAgent` is a peer harness, not a host for OpenCode; wrapping one harness in
another would duplicate their responsibilities
([ADR-0001](../adr/0001-the-integration-contract-is-aiagent-not-harnessagent.md)).

## Session ownership

One `OpenCodeAgent` drives OpenCode sessions. The MAF agent session holds only the OpenCode session
reference, beside the `StateBag` that MAF itself keeps there; OpenCode stays the source of truth for conversation state, so this package does not
keep a second conversation state.

## Harness and orchestration boundary

OpenCode stays the harness: its tool loop, context, compaction, permissions and session state are
not reproduced here. MAF stays the orchestration runtime: its workflows, checkpoints, fan-out and
human-in-the-loop are not reimplemented here. Each runtime keeps the responsibilities it already
owns; the layer above MAF belongs to a separate, later repository.

## A run

One run sends one prompt and returns every answer that the prompt leads to. The delivery of the
prompt opens the response, and the next end of a root-session turn closes it:
`session.execution.succeeded`, `session.execution.failed` or `session.execution.interrupted`.
A background job (a subagent or a shell) outlives that turn, and OpenCode puts a notice in the
session's inbox when the job ends. The delivery of such a notice opens the response again until the
next root end, so the caller gets the answer that the model gives after the job. A notice delivered
while the response is open changes nothing. The text of a child session never contributes.

A notice is a synthetic inbox item whose `source` is not `automation`; a scheduled task arrives the
same way but is another prompt's work. Another user's prompt does not open the response either. The
stored messages carry the same kinds, so live events and stored messages follow one rule. Like the
CLI, this attributes turns by time and kind, not by cause: the notice of another client's job in the
same session also counts. When someone else's prompt joins a turn that our notice opened, the run
returns the one shared answer, because it cannot be split.

Each turn keeps its own OpenCode message IDs in the response, so a caller can take the last message.

The run ends when a check finds nothing left: the root session is idle, then no job, no inbox item
and no active session of this run remains. A check starts after each end of a remembered or owned
session. Events that already wait are read before a finished check counts. After the check the run
reads the stored messages once and adds only the content that the live stream missed, because a
session can go idle before its last events arrive. The CLI does the same on every run.

A failed original turn and a server shutdown throw at once, without waiting for background work.
Otherwise the first failed turn of the response decides after the stored read, so its text is not
lost. A user's interruption is not a failure here, while the CLI exits with an error for it:
the caller still gets the partial answer.

The prompt uses `Delivery.Queue`: a busy session queues it behind the existing turn, rather than
steering it into another prompt's work as the CLI does. This preserves prompt isolation. Reverse
this difference only with an approved change to that isolation contract, or if upstream changes
make Queue cease to provide the boundary.

Cancellation therefore gates root interruption on this run observing its exact delivery, through
the matched live inbox event or the exact projected user message. The CLI
interrupts without that gate (`packages/cli/src/run/noninteractive.ts:222,262–266` at v2.3.0): it
steers, while before our queued prompt's delivery the active turn is certainly someone else's.
Reverse this gate if delivery switches to steer. Queue isolates delivery order, not an interrupt's
reach after delivery.

Background selection uses the server's admitted `Prompt.Time.Created`: descendant jobs with
`Time.Started >= Created` belong to the wait, without a running-only status filter. This is the
CLI's time-boundary heuristic, not exclusive causal attribution: another client can start work in
the same tree after admission. Selected owner and subagent-child sessions stay remembered in
first-seen order. The check reads jobs, then remembered-session inboxes, then owned active
sessions, the order in which work moves. Root idleness alone does not establish descendant completion.

A persistent shell does not hold the run and is not stopped: the session lives on after the run, and
its next turn may need the server that the agent started. The CLI skips it too, but stops it because
its own process exits.

An end that arrives during the idle wait or the queries causes one more check, not polling. Pending
work with no new end waits on events while permission handling continues. We check after ends of
remembered **or owned** sessions, whereas the CLI wakes only for remembered sessions. This bounded
widening keeps a child's end from being lost before its job is first listed. Reverse it when upstream
supplies equivalent pre-list descendant tracking, or when it attaches unrelated work and the scope
rule is revised. Remembered membership alone never grants permission ownership.

The following approved differences delimit this wait:

- **Original failure exit (D2).** Failed and Shutdown original turns throw without background
  draining, so established failures are not delayed. Reverse with an approved failure-drain policy.
- **Fail-closed queries (D3).** Root permission-list failures and unsupported-content-type job-list
  failures propagate rather than becoming empty lists as in the CLI. The pinned server supports
  these endpoints; false emptiness can strand work. Reverse only with an equivalent recorded
  recovery path. Wait, inbox and active failures already propagate upstream.

### Declined child work

Every selected row counts while listed, even a cancelled subagent whose permission request
this run rejected without feedback. A successful reply does not prove settlement. An execution
start does not authorize another check.

OpenCode v2.4.3 could retain the row without reporting to the parent
([upstream issue 54180](https://github.com/anomalyco/opencode/issues/54180)). At v2.6.6 a
decline that stops the step records a [user interruption](https://github.com/anomalyco/opencode/blob/bd15a6c20e7fc1af357e209f5627f184e644c40c/packages/core/src/session/runner/step.ts#L419-L427).
The server [settles the child and attempts delivery](https://github.com/anomalyco/opencode/blob/bd15a6c20e7fc1af357e209f5627f184e644c40c/packages/core/src/session/execution.ts#L301-L341)
instead of retaining the execution for restart. The [upstream regression](https://github.com/anomalyco/opencode/blob/bd15a6c20e7fc1af357e209f5627f184e644c40c/packages/core/test/session-execution.test.ts#L394-L445)
checks the parent's cancellation notice, empty pending jobs and released claim. This removes
the reason to discount a declined child's row.

A child's terminal can precede job settlement and [parent notification](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/v2.2.0/docs/guide/streaming.md#L284-L288).
Delivery can fail or wait for a restart. A wake arriving after the final quiet check can outlive
the run. A recheck can also find a listed row with no later job event. A later qualifying
terminal, reconnect or caller cancellation may then be required. Retained error rows, failed
image notifications, restart notices without a wake and stuck inboxes have similar liveness
limits. The waiter does not poll or force acknowledgments. Successful job-to-inbox-to-active
handoffs do not establish an atomic snapshot across endpoints.

## Permission requests

The caller's callback answers a permission request; with no callback the agent rejects it, so
nothing is approved; a missing callback is not itself an exception
([ADR-0002](../adr/0002-permission-requests-go-to-a-caller-callback.md)). The agent answers only
requests of its own OpenCode session and of that session's children, because one OpenCode server
carries the requests of every client.

After prompt admission, before reading or mapping queued turn events, the run lists and answers
its root session's pending requests in returned order. This admission pass does not enumerate
descendants' pending requests, so it cannot recover a child ask emitted before subscription unless
a later reconnect snapshot includes it. Live owned asks remain answerable until the run ends.

Every consumed replacement `server.connected` frame takes one root-location pending-permission
snapshot: one root lookup supplies its current directory, then one explicit-location list is
answered in returned order through the same ownership and request-id ledger. No session enumeration
or additional location query is made. Root lookup, location-list, callback and reply failures remain
observable. A prior cached-negative ownership result stays negative. A request can be missed if
the root, or a child, moved to another location after the child was created
(`packages/core/src/session/move.ts` at v2.3.0 moves only that one session).

The shared run-scoped responder attempts each request id once, across snapshot and live events,
and reconciles serially. Unlike the CLI's concurrent reconciliation and lack of id deduplication,
this avoids concurrent or repeated caller side effects and preserves sequential responder state.
Reverse these differences with an explicitly revised callback/idempotency/concurrency contract or
upstream semantics that make them unnecessary. Caller replies are passed through unchanged,
including message-less Rejects. The no-handler Reject carries feedback so the model can
continue without the action.

If a callback throws, is cancelled or returns no reply, the responder awaits one Reject with
`Message` omitted and `CancellationToken.None`. It propagates the original exception, including
when the request was already gone, or an aggregate with the callback error first and the
rejection error second if cleanup fails. A message would turn the decline into
[model feedback](https://github.com/anomalyco/opencode/blob/bd15a6c20e7fc1af357e209f5627f184e644c40c/packages/core/src/permission.ts#L405-L425).
The shutdown workaround is no longer needed: OpenCode v2.6.6 records a
[user interruption without restarting the turn](https://github.com/anomalyco/opencode/blob/bd15a6c20e7fc1af357e209f5627f184e644c40c/packages/core/test/session-permission-decline.test.ts#L274-L300)
when a decline stops it.

In OpenCode v2.6.6, Reject settles other pending requests only in the same session with
equal `source?.messageID` values, including two absent values
(`packages/core/src/permission.ts:412-413`, `packages/core/test/permission.test.ts:948`).
In v2.3.0 the filter matched only the session; Always reevaluated pending requests after
saving a rule (`packages/core/src/permission.ts:317-335,340-362`). Server settlement can
race our list and reply. The adapter tracks replies by request ID. It neither treats a
Reject as an answer to every request in the session nor evaluates or persists rules.

A failed reply to OpenCode leaves the run as an exception; a reply that the permission request was not found is ignored, because the request is no longer pending; other not-found replies, such as a missing session, still leave the run as an exception. OpenCode's non-interactive client ignores every reply failure; the agent surfaces them because a request whose answer was lost otherwise blocks its session without a trace. The step is reverted if OpenCode starts retrying or reconciling lost replies itself.

## Live-event admission and reconnect recovery

The first `server.connected` admits this run's subscription to the SDK client's shared feed
before the prompt is sent. It can be a cached marker shared with other subscriptions and is
no guarantee of current connection liveness. It does not trigger reconnect recovery; the
post-prompt root permission pass still runs.

The [SDK live bus](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/v2.2.0/docs/architecture/client-runtime.md#L674-L710)
retries ordinary attempt failures indefinitely, including initial failures and HTTP 401, and reports
them through its connection state while the subscription stays open. The run ends at the sixth failure
in a row, the drop included: about 5 to 15 s after a drop. A server that restarts at the same address
gets that time to answer. The error says that the server did not come back and that the session can
continue later; the SDK's last failure is its inner exception. The same number applies to a first
connection that never succeeds. Events received before the end are delivered first. When the network
disappears without closing the connection, the SDK notices only after its 45 s idle window, and the
count starts there. The turn may still finish on the server. `NetworkTimeout` does not bound the event
subscription or the run; the caller owns the run's deadline through its cancellation token.

The live bus reconnects without replay or a shared projection cursor. A later marker signals
a possible gap and triggers an authoritative refresh. It is consumed sequentially after any
current query, callback or yielded update resumes. Its permission pass precedes the message query.
The run keeps the same subscription and sends no new prompt.

Message recovery walks descending 200-message pages to the exact typed user id, following opaque
cursors without repeating Order, then reverses the collected suffix without timestamp sorting.
Each stored idle closes the response and each stored notice opens it again, as in the live stream.
An absent user before observed delivery leaves the prompt queued and ordinary mapping unchanged.
An absent user after observed delivery fails explicitly, including on the final read.
Neither root activity, SessionInfo.Outcome nor assistant Finish establishes that prompt's outcome.

After delivery evidence, each reconnect invalidates open parts' live-start authorization, not
their emitted prefixes. Ended snapshot text/reasoning recovers its missing suffix immediately.
Gap-spanning or first-seen mid-part deltas remain raw until a full ended value arrives; a newly
observed live start streams normally. Buffered starts/deltas cannot reopen snapshot-ended keys.
The key is kind, assistant id and separate text/reasoning ordinal. Equal or non-prefix full values
are silently skipped without replacing previously emitted text, as in the CLI.

Completed/error stored tools recover missing calls and results independently. An error tool
recovers a call only when it ran (`time.ran`): a tool that fails while its input streams is stored
with empty input and was never called, so only its result is recovered, as the live path emits it.
A Running tool emits its call from structured Input immediately and remains open for its live
result. Streaming input strings are never parsed into arguments. Filtered duplicate calls/results
never reopen a call; only actual completion or failure closes remaining calls with interrupted
results. A finished assistant with stored tokens and no step error supplies usage once across
snapshot/live overlap, with the existing rounding and token-field mapping. The live path maps
usage only from an ended step. Stored messages only supply missing content, so a stored item that maps
to no content is not emitted; recovered content keeps its stored item as `RawRepresentation`. Unknown
stored outcomes retain the non-failure default.

A reconnect during background work starts one new check, because an end may have been missed. A turn of
the response that is still open in the stored messages starts none: it still runs, or the restarted
server resumes it, and its own end starts the check. A managed OpenCode service resumes such a turn; a
plain `opencode serve` does not, and the run then lasts until the caller cancels it. A stored failed
idle throws its error after the final read, or `Session error: the turn failed while the event stream
was reconnecting` when no error is present. Observed Shutdown fails immediately. Unseen Shutdown cannot
be reconstructed: the server stores no idle for it, so the resumed turn is followed instead
([OpenCode v2.6.6](https://github.com/anomalyco/opencode/blob/bd15a6c20e7fc1af357e209f5627f184e644c40c/packages/core/src/session/execution.ts#L301-L318)).

### Terminal subscription faults

The SDK queues at most 4,096 selected events per subscriber. Overflow ends that subscription
with `OpenCodeEventSubscriberOverflowException` and discards its unread SDK backlog. An escaping
source fault instead preserves the SDK's queued prefix before surfacing the original exception.
The adapter eagerly transfers yielded events into its own unbounded run queue. An SDK overflow
cannot discard a prefix already transferred to that queue.

The run emits the mapped prefix in order, closes open calls with interrupted tool results, and surfaces
the subscription error when it reaches the fault. A subscription that ends or faults before a check
finished always fails the run. That alone starts no cancellation sweep, new subscription, or prompt
resend.

### Reconnect divergence records

Each decision below is under the maintainer's 2026-11-15 delegation, “decide from the two north stars”.

| Record | Difference and reason | Reversal trigger |
|---|---|---|
| **R8-0: replacement connections** | Under that delegation, survive/recover the SDK's replacement connection; ignoring the gap loses the run. At OpenCode v2.3.0, the CLI could win an independent wait/projection race, but did not revive its subscription on a drop (`packages/cli/src/run/noninteractive.ts:144–151,242–253`; `packages/client/src/promise/shared-events.ts:46–65`). | The SDK stops reconnecting, or the CLI adopts reconnect. |
| **R8-a: permission recovery** | Under that delegation, take one root-location pending list filtered through existing ownership, in returned order; CLI reconciles only root at admission. Otherwise an owned same-location child ask can be lost in the gap. Moved-session and cached-negative limits above remain. | Upstream supplies equivalent owned-request replay/reconciliation, or the ownership/snapshot contract is explicitly revised. |
| **R8-b: per-part delta handoff** | Under that delegation, recover ended parts immediately while only gap-spanning/mid-part keys wait for full ends. New live starts stream normally; the CLI renders text/reasoning at ended boundaries. This preserves MAF cadence without insertion or duplicate content. | The SDK supplies an exact part/delta resume cursor, or an approved MAF replacement-update contract removes per-part suppression. |

**R8-b known limits (CLI prefix parity, not another divergence):** we compare the provider's final
text with the deltas we already streamed, not two full values, so when OpenCode uses the provider's
end text (`packages/core/src/session/runner/publish-llm-event.ts:227` at v2.3.0), the rest of a part that spanned
the gap can be dropped. A retried step can reuse assistant id and restart ordinals, also silently
omitting later non-prefix content. No attempt-reset or replacement-update protocol is introduced.

## Run activity

The adapter captures the caller's current `Activity` once, on the first pull of the run, and
enriches that same activity throughout the run. Empty text adds no tags. Without a current
activity there is no enrichment or server-info lookup. The adapter never creates, stops,
renames or sets the status of an activity. MAF's optional `OpenTelemetryAgent` owns invocation
spans and its own identity, usage and provider telemetry, including `gen_ai.provider.name`.
The adapter supplies these OpenCode facts because MAF does not read them from the raw
representations on individual response contents.

| Tag | Value |
|---|---|
| `gen_ai.conversation.id` | Resolved OpenCode session id. |
| `gen_ai.response.model` | Model id of the latest accepted live step start in the response. |
| `opencode.model.provider_id` | The same step's OpenCode model provider id, verbatim. |
| `opencode.cost` | Running sum of the observed step costs of the response as an unrounded USD `double`, including numeric zero. |
| `opencode.server.version` | Version returned by the OpenCode server-info request. |

Cost follows the response's emitted `UsageContent`, turns after background jobs included. A live `SessionStepEnded` that emits
usage contributes its cost regardless of finish reason. `SessionStepFailed` and recovered
assistants with a stored error emit no usage and contribute no cost. Recovered usage contributes
the stored cost when present. Snapshot/live overlap contributes only when it emits usage.
Recovered usage without a stored cost adds nothing, even if a later raw-only duplicate carries
cost. Session-wide totals, child sessions and other prompts' turns do not contribute. Model and
provider come only from live starts of the response's own turns. A step known only through
recovery leaves the prior observed model and provider unchanged. Missing observations produce
no tag.

The first eligible run starts one server-info request per agent after session resolution and
before starting the event subscription. That run's caller token controls the request. With
an attached session, a nonempty run with a current activity can supply an already-cancelled
token. The lookup result determines what the agent caches. A successful lookup supplies the
version to other eligible runs even if the first caller has cancelled. A failed or cancelled
lookup caches absence, so later runs do not retry or set a version tag. Other eligible runs
share the task and can wait for it to settle even after their own cancellation. The adapter
sets no deadline for this wait. Each run checks its own caller cancellation after the lookup,
before setting the version tag or subscribing.

Prefer a distinct invocation activity per run: sharing an ambient activity can conflate run
attribution. These tags include the session, model and model-provider identifiers, the observed
cost and the server version. They do not include paths, URLs, hostname, process id or payloads.
The observed USD sum is not a billing reconciliation.

## Cancellation

A cancelled run interrupts the turn on the server. This is the one step beyond
`GitHubCopilotAgent`, which only passes the token to its calls: without the interrupt, a cancelled
run would leave the turn running on the server. The step is dropped if OpenCode starts ending a
turn when its client goes away.

**Finite cancellation sweep (M1, D4).** After acknowledged prompt admission, caller cancellation
awaits a best-effort sweep, including when a cancelled streaming consumer disposes while holding an
update. Before observed delivery, its sole action is cancelling that exact prompt's inbox id. After
observed delivery it awaits that inbox cancellation, then one descendant-job snapshot, then starts
and awaits all selected mutations concurrently: the root interrupt, each selected subagent child's
interrupt, and each selected shell's removal. Selection uses `Time.Started >= Prompt.Time.Created`,
regardless of status or permission replies. Images and unknown kinds receive no
mutation. Shell removals share one root-session location lookup, started only if a shell is selected;
a failed lookup skips every removal but not the interrupts. Removal addresses `ShellId`, not the job
registry id, and destroys retained shell output. Interrupt requests omit Resume and do not retry an
idle no-op. This partially mirrors the CLI's interrupts and shell removals at v2.3.0
(`packages/cli/src/run/noninteractive.ts:262–275`), which remain at
[v2.4.3](https://github.com/anomalyco/opencode/blob/v2.4.3/packages/cli/src/run/noninteractive.ts#L258-L287).

The cleanup runs in at most four dependent stages: inbox cancel, job snapshot, root-location lookup,
then shell removal. The interrupts run alongside the lookup. Each stage is bounded only by the SDK's
inactivity window (`NetworkTimeout`), which re-arms with network progress (SDK
[request guide](https://github.com/opencode-dotnet/opencode-sdk-dotnet/blob/v2.2.0/docs/guide/requests.md#L247-L255)).
A server that stops responding delays caller cancellation by about
four windows; a server that keeps answering slowly has no total bound. This is a known limit, not a
wall-clock guarantee.

Every cleanup call uses `CancellationToken.None` so the already-cancelled caller token cannot
prevent sending it. Each action tolerates only `OpenCodeException`, including the SDK's own
inactivity-timeout `OpenCodeTransportException`, and proceeds independently. Such failures never
replace the caller's cancellation. Non-SDK cleanup failures still propagate and can replace the
caller's cancellation, including `ObjectDisposedException` if the client is disposed during cleanup.
Cancellation tolerates SDK failures while permission-reply failures
surface because a lost reply blocks a session without a trace, whereas a failed cleanup leaves the
caller already informed by cancellation. The run cancels and joins its idle wait before the sweep and
drops that wait's own failure, because the caller already gets the reason the run stopped. Responder
rejection also finishes before the sweep; the bus closes afterwards.

**Admission uncertainty (M3).** `PromptAsync` retains the caller token and arms the sweep only on a
successful admission response. This differs from the CLI, which checks before sending but does not
pass its abort signal to the prompt (`noninteractive.ts:214,217–224,261` at v2.3.0): the GitHubCopilotAgent
north star passes caller cancellation to its calls. Admission is idempotent and uninterruptible
upstream (`packages/core/src/session/session.ts:155–167` at v2.3.0), so a cancelled request can lose the
response despite admission. Such a prompt receives no sweep. Reverse this divergence when the SDK
or OpenCode supplies an admission result that survives a cancelled request.

**No cancellation drain.** The sweep ends without following wakes or waiting for quiet, unlike the
CLI (`noninteractive.ts:165–166,257–258,276–282` at v2.3.0). The GitHubCopilotAgent north star returns control
to the caller on cancellation; no second cancellation lifecycle is added. Reverse this divergence
with an atomic tree-cancellation API or an approved cancellation-drain contract. Images, late jobs,
later wakes and work whose discovery or mutation failed can survive. Time-based selection can
include another client's work. A root interrupt targets the session's active execution, not a prompt
identity; after delivery it can hit another client's turn, including in the background phase or just
after our original turn ends, as in the CLI. The delivery gate removes only the certainly-foreign
pre-delivery case. Delivery unseen during reconciliation or a permission callback before the turn
reader observes it live or in the stored messages, or racing cancellation after its delivery flag was read, can leave our own started turn
running because inbox cancellation is then a no-op. Local idle-wait cancellation itself proves
neither server termination nor continuation.

## Not supported

`AgentRunOptions` is ignored, `ResponseFormat` included. OpenCode forms and questions are not MAF
content.

**Forms (D5).** No form/global-form reconciliation, cancellation or replies are added; this contract
handles permissions only. Unlike the CLI's question cancellation and unsupported-form failure,
an ignored form can block a descendant indefinitely. Caller cancellation ends the local wait, not
the form. Reverse this difference when forms receive an approved contract.

## Thin boundary

MAF moves monthly and ships breaking changes. MAF types stay inside this one package, so a MAF
break is absorbed here.

## Dependency direction

This package depends on the published OpenCode .NET SDK; the SDK never depends on MAF. The
dependency runs one way so the OpenCode client remains independent of the orchestration runtime.
`platform-and-packaging.md` owns the published-package-only dependency rule.

## Upstream as the north star

Hand-written behaviour follows the first-party behaviour at the pinned versions. For the agent
contract, that is MAF's first-party external-runtime providers: `GitHubCopilotAgent` in
`Microsoft.Agents.AI.GitHub.Copilot`. For session behaviour, it is OpenCode's first-party clients.
These are the behaviour consumers of each runtime already meet, rather than a second contract
invented by this adapter. `feature-parity.md` lists the provider's features and the proof for each.

A divergence is the maintainer's decision, recorded in this document with its reason and the
trigger that reverses it.

The SDK 2.2.0 package pins OpenCode v2.6.6. Versioned source references below record observations
at the versions named.

### Mirrored behavior verified at OpenCode v2.3.0

The limits and approved differences above qualify this list; it is not full CLI parity.

1. Permission ownership follows the root-or-parent-chain rule — `packages/cli/src/run/noninteractive.ts:84–95`.
2. Permission asks are answered before the own-session event filter — `packages/cli/src/run/noninteractive.ts:153–172`.
3. Completion waits for admission-time-selected descendant jobs — `packages/cli/src/run/noninteractive.ts:181–207,238–254`.
4. Pending root permissions are reconciled after admission — `packages/cli/src/run/noninteractive.ts:224–235`.
5. Tool names come from input-started, with `tool` if absent — `packages/cli/src/run/noninteractive.ts:527–534`.
6. Subagents run in the background and can ask after parent turn end — `packages/core/src/tool/plugin/subagent.ts:52–55,201–224`.
7. Reject settles the session's other pending requests — `packages/core/src/permission.ts:317–335`.
8. Open calls close with interrupted-tool text — `packages/core/src/session/runner/llm.ts:425–435`; the common prefix matches, but the adapter does not append upstream's child-session suffix.
9. Attribution uses server admission time, Started >= Created, without a running-only filter — `packages/cli/src/run/noninteractive.ts:184–198`.
10. Quietness checks selected jobs, remembered inboxes, then owned active drains — `packages/cli/src/run/noninteractive.ts:181–207`.
11. Permission listening stays alive during idle waits and terminal-wake cycles — `packages/cli/src/run/noninteractive.ts:142–178,242–253`.
12. CLI captures execution-end before queries and wakes only for remembered sessions — `packages/cli/src/run/noninteractive.ts:80,164–170,242–253`; we also check after ends of owned sessions, as recorded above.
13. Cancellation partially mirrors the CLI's inbox, selected-child interrupt and shell-removal actions — `packages/cli/src/run/noninteractive.ts:262–275`; the delivery gate, admission uncertainty and no-drain boundary above qualify it.
14. The stored read uses descending pages, timeline/content order and prefix-only suffix recovery — `packages/cli/src/run/noninteractive.ts:318–353,388–392,596–638`; the R8 records qualify delta streaming, tools and transport survival.

### Experimental SDK declarations used by the provider

The provider accepts OPENCODE001 for these SDK declarations in its background job-list, session-wait and cancellation-sweep paths; the inventory is audited against product source whenever a use changes.

```text
OpenCode.Sdk.OpenCodeClient.Experimental
OpenCode.Sdk.ExperimentalClient
OpenCode.Sdk.ExperimentalJobListRequest
OpenCode.Sdk.ExperimentalJobListResponse
OpenCode.Sdk.ExperimentalSessionWaitResponse
```

The canonical inventory is embedded directly in the SDK-marker tripwire. The SDK's consumer opt-in
is accepted only in narrow referencing expressions or declarations through OPENCODE001 pragma
pairs, never project-wide NoWarn or Experimental annotations on adapter types. Review a changed SDK
marker before removing or narrowing its opt-in and inventory row. Test-only job-status construction
is not another product dependency or inventory entry.
