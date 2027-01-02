# Agent Integration Architecture

Date: 2027-01-02

How `OpenCodeAgent` meets the features in `feature-parity.md`: what a run sends to OpenCode, when it
ends, and what the caller gets. Projects, packages and dependencies live in
`platform-and-packaging.md`.

Checked against OpenCodeDotNet.Sdk 2.2.2, which is built for OpenCode 2.6.7.

The oldest OpenCode that works is 2.6.0. On it, 137 of the 139 server tests pass, and the other two only expect a
newer text. Before 2.6.0 there is no `experimental.step`, the hook with which the bridge notices during a run that
something has changed (124 pass on 2.5.0 and 2.5.1). When somebody else then adds a skill or an agent with an ID of the
application, the run goes on without an error. The application's agents are missing after OpenCode has loaded its
plugins again, and its endpoint after a move to another directory. On 2.4.0 (99 pass), functions and an answer in a
form fail with "status 404". So a run asks for the version first, and fails on an older one before it creates a session. It fails too when the server
does not know the question: OpenCode before 2.4.0 answers "not found", and OpenCode 1 its web page. When a gateway refuses the question, or the version is
that of a build from source, the run goes on with a warning in the log.

## Boundaries

`OpenCodeAgent` derives from MAF's `AIAgent`, so an OpenCode session can be a node in a MAF workflow
([ADR-0001](../adr/0001-the-integration-contract-is-aiagent-not-harnessagent.md)).

- OpenCode stays the harness: its tool loop, context, compaction, permissions and sessions are not
  rebuilt here. MAF stays the orchestration runtime: its workflows, checkpoints and human-in-the-loop
  are not rebuilt either.
- The MAF agent session holds the OpenCode session ID, beside the `StateBag` that MAF keeps there.
  The conversation itself lives only in OpenCode.
- MAF moves monthly and breaks its API. MAF types stay inside this package, so a break is absorbed
  here. The OpenCode SDK never depends on MAF.

Two first-party sources decide how things behave. For the agent contract it is Microsoft's
Copilot provider. For everything about a session it is OpenCode's own client, `opencode run`
(`packages/cli/src/run/noninteractive.ts`, "the CLI" below). A difference from either is the
maintainer's decision and is written down here with its reason.

## A run

A run sends one prompt and returns every answer that the prompt leads to.

1. The run moves a continued session when that is necessary (see "The session's configuration"). It
   subscribes to the server's events and waits for the first `server.connected`. Then it configures the
   session: agent profile, model, instructions, MCP servers, permission rules and functions, each only
   when the application set it.
2. It sends the prompt with `SessionInboxDelivery.Queue`. A busy session finishes its current turn first.
   OpenCode's default, which the CLI uses, steers: the prompt joins the running turn. A run needs a turn of
   its own. Otherwise it would return the answer to another client's prompt, and a cancelled run would stop
   that client's work.
3. It answers the permission requests and forms that the session has pending.
4. The delivery of the prompt opens the response; the end of that turn closes it.
5. A subagent or a shell in the background outlives the turn. When it ends, OpenCode puts a notice in
   the session's inbox, and the delivery of that notice opens the response again. The caller also gets
   the answer that the model gives after the job.
6. When nothing of the run is left, the run reads the stored messages once and adds what the live
   events missed.

### One run at a time in a session

OpenCode takes a second prompt for a busy session and answers it later. Two runs would do more than wait: the functions, the instructions, the rules
and the hooks belong to the session, so each run would get those of the other. So a run is refused while another one of the same client is under way in the session, also
when its session object is another one with the same ID. That holds from before its first request until it has taken back what it added.

- A run with `AllowBackgroundResponses` ends when OpenCode has the prompt. So the next prompt can wait behind its work, and fetching the answer is never refused.
- The list belongs to the `OpenCodeClient`. Only the server could know of the runs of two clients or two processes.
- A session that another client of OpenCode keeps busy is not refused. The prompt waits.

### What a run returns

Every update keeps its event or stored item as `RawRepresentation`, and every turn keeps its own
message IDs. The text of a subagent's session is not part of the response.

### What the prompt contains

The prompt's text is the text of all input messages, whatever their role. OpenCode's prompt is one user
message, so a `system` message has no more weight in it than the others. What the model must trust belongs in
`instructions`. The run does not move `system` messages there, because MAF's OpenAI and Foundry endpoints turn
the `system` role of a remote caller into a `system` message: that caller's text would get into the system
prompt, and it would stay there after the run, because the instructions belong to the session.

A `DataContent` goes with the prompt as an inline file. A `UriContent` with a `file:`, `data:` or `media:` URI
goes as it is; `media:` is how OpenCode names a file of an earlier message when a client asks for references.
The server reads and checks them. OpenCode accepts the bytes, so this package writes no temporary file. Any
other URI and a hosted file or vector store fail the run before anything is sent. OpenCode's prompt API takes
no web link and has no hosted files; an OpenCode plugin, which runs inside the server, could pass them on, and
this package has none. Microsoft's provider sends only `DataContent` and leaves every other attachment out
without an error.

A message whose `AuthorName` is another agent, or a person, begins with that name in brackets: OpenCode's prompt has no
authors, and an agent that takes over has to know who did what. So the tool calls of that agent go along, too, each with its
name, its input and its result. Input and result are cut after 500 characters, with a note, because the model can read
the files itself and pays for all of it. The answers of this agent have its name as `AuthorName`, as those of the
framework's own agent do. The names are a help and no protection: any text can imitate them.

A message without an author, or with the agent's own name, is only its text; its tool calls are in the session already. The
one exception is a result whose call is not among the messages: it answers a call that [an earlier run](#what-counts-for-one-run-only)
has left to the caller. It is never cut, whoever brings it, because the model finds it nowhere else. A result that is no text
becomes JSON, as that of a function of the application. Without any text the prompt is empty, as in Microsoft's provider: the
model goes on with what the session holds. A new session holds nothing, and the run fails when the model's
provider refuses that.

### When a run ends

After each end of a turn the run checks what is left: it waits until the session is idle, then looks
for jobs, then for queued messages, then for running sessions. Work moves in that order, so the check
cannot miss it.

- Only jobs that started after the server admitted the prompt count, in the session and its
  subagents. Only the sessions of those jobs count when the run looks for queued messages and running
  sessions: an older subagent can itself be waiting for this run.
- A subagent reports each time it becomes idle, and it can work again after its report, for example when
  its own background shell ends. No job names it then. The run therefore learns the sessions of its
  subagents from the job events of the whole turn, also of jobs that end before the first check. The CLI
  learns them only from the job list and loses the answer that follows such a late report.
- A persistent shell does not hold the run and is not stopped. It is meant for the session's next
  turns. The CLI does not wait for it either, but stops it because its own process ends.
- A queued message starts its turn within moments. One that was queued without waking the session
  never does, so the run waits two seconds for a turn to start and then ends. The CLI does the same.
- A job that somebody cancels sends its notice, or none when the cancellation was quiet, and the server
  does not tell which. The run waits the same two seconds for it. A notice that takes longer is missed.
- The attribution goes by time and kind, as in the CLI, not by cause. The job of another client that
  starts in the same session during the run also counts, and so does a synthetic message that another
  client sends while the run waits for a job. The messages of scheduled tasks and watched events do not
  open the response.

Limit: OpenCode reports one end for everything that a session does without a pause. When another client
queues a prompt while this run's turn is still going, OpenCode answers both and then reports one end. The
run then also returns the other answer, and fails when that part fails. The CLI does the same.

### When a run fails

- A failed turn and a server that shuts down throw. The first failure wins over a later one. A failed
  prompt turn ends the run at once, without waiting for its background jobs; after a failed answer to
  a notice the other jobs still count.
- The session can stop before it takes the prompt, for example because its agent does not exist. The
  prompt then stays queued. The run waits until the session is idle, takes the prompt back and throws
  the session's error. If the session took the prompt after all, the run goes on.
- When another client removes the prompt from the queue, the run throws. The CLI waits on.
- When a user interrupts the turn, the run ends normally with the partial answer. The CLI exits with
  an error.
- A failure of one of the run's own requests ends the run. The CLI ignores a failed permission list,
  a failed form list and a failed permission reply; here an answer that got lost would block the
  session without a trace.
- Tool calls that are still open at the end get the result `Tool execution interrupted: <tool>`.

### When a run stops early

When the caller cancels, stops reading, or the run fails on this side, the run stops its work on the
server and then returns. Microsoft's provider gives up its session at the same moments; an OpenCode
session would go on working unattended.

1. It takes the prompt back from the queue. If the session never took the prompt, that is all: the
   running turn belongs to someone else.
2. It interrupts the session's turn.
3. It cancels the subagents, scripts, shells, image jobs and video jobs that the run started, except
   persistent shells, and asks OpenCode not to announce it: a notice would start a new turn.
4. OpenCode announces a subagent that was working all the same, and a subagent that works again after its
   report has no job that could be cancelled. So the run also interrupts every subagent that is still
   active, and then the session that its report has woken, until none of them is. It interrupts again as
   soon as one of them is idle: OpenCode's wait for a session goes on into the turn that a report starts.
5. It takes back the reports "Subagent cancelled" that no turn has taken. The session's next prompt would
   otherwise wait for an answer to them. A report that a turn has taken stays in the history. This step can
   go when OpenCode's quiet cancellation no longer reports a subagent that was working.

All steps together get ten seconds. A step that fails does not replace the error that the caller already
gets, and it is not repeated; the log says that the session can still be working. The caller's token does
not go to the prompt request: a request that is cancelled halfway leaves open whether the server took the
prompt. A cancelled run gives it ten seconds for the answer. When the answer is lost, also behind a
gateway, the run takes the prompt back or interrupts its turn in the same way. It misses a prompt that the
server takes only afterwards.

Limits:

- The model's provider can still charge for an image or a video that it has started. `opencode run` leaves
  these jobs running; in OpenCode's terminal UI the user can cancel them, through the same API.
- An interrupt goes to the session, so it can also hit a turn that another client started there in the
  meantime. It also holds back a prompt that another client has queued, until something wakes the session.
  While the run stops its subagents, it interrupts whatever starts in its session, also another client's
  prompt. The CLI does the same while it follows the session.
- When a cancelled subagent is idle and only waits for its own background work, OpenCode stops all of that
  work, its older jobs and persistent shells included.
- A subagent of an earlier prompt can still be working. The run leaves it alone, but cancels the jobs that it
  has started since this run's prompt.
- The run lists its jobs once, so a job that starts while the stop still takes effect can be missed. A job
  that ends just before it is cancelled still announces itself and wakes the session. The CLI
  follows the session until it is quiet; here the caller gets control back unless the run had subagents.
- A subagent that finished or failed before the stop can leave its report in the queue. The run does not
  discard it, because the model would not learn of the result otherwise. The session's next prompt then gets
  a model turn about the report first. The CLI does not discard it either, but it waits until the queues are
  empty and interrupts each turn that starts meanwhile, so its next prompt has no such turn. The run gives
  control back earlier.
- A subagent that cannot be stopped does not keep the others going; the log names the failure.

## Permission requests

The application's callback answers a permission request. Without a callback the run rejects it with a
message, so the model continues without the action
([ADR-0002](../adr/0002-permission-requests-go-to-a-caller-callback.md)).

- One server carries the requests of all its clients. The run answers only those of its own session
  and of that session's subagents, whichever prompt caused them. When it cannot look up whose session
  it is, it does not answer, and looks again at that session's next request or after a reconnect. The
  CLI looks once.
- Each request goes to the callback once and one after the other, also after a reconnect. The CLI
  answers the requests that it finds pending in parallel.
- The callback's reply goes to OpenCode unchanged. A rejection without a message stops the turn; a
  message lets the model continue. OpenCode applies a rejection also to the other open requests of
  the same step, and the callback does not get those any more.
- When the callback throws, is cancelled or returns nothing, the run rejects the request and throws
  the callback's exception. A cancelled run does not wait for the callback.
- The run reads no events while the callback runs, so it notices only afterwards that the server is gone.
- A reply to a request that is no longer pending is ignored.

Limits:

- A request that a subagent of a continued session opened before the run is answered only after a
  reconnect. The CLI looks for such requests in the session itself only, too.
- After a reconnect the run looks for open requests in the session's own directory. One from a subagent that
  moved to another directory is missed when it was opened during the gap.
- The server owns the permissions. Every client that can reach it can also answer a request, and the
  first answer counts. It can change a session's rules too; OpenCode replaces them as a whole, so of two
  changes at the same moment one gets lost.

## Forms and questions

`OnFormRequest` answers the forms of the same sessions as above. It gets OpenCode's form and returns the SDK's
answer. Copilot has two callbacks for this, for a question and for a form; OpenCode has one form for both.

- Each form goes to the callback once, one after another, and not when another client was faster.
- `null` means that nobody answers. The run cancels the form and goes on: the model reads that nobody answered
  its question, and a tool or an MCP server deals with a cancelled form itself.
- OpenCode checks the answer. When it refuses it, the run cancels the form and fails with OpenCode's text. The
  callback is not asked again, because that could go on forever.
- OpenCode does not fill in the default of a field, and a field whose condition is false must not be answered.
- When the callback throws or is cancelled, the run cancels the form and throws the callback's exception.

Without a callback the run does what the CLI does, with one exception:

- A question of the agent is cancelled with a message, and the model goes on without an answer.
- Any other form is cancelled and fails the run, also when another client answered it first. The run then
  [stops early](#when-a-run-stops-early); the CLI first waits until the session is idle.
- **The exception is the web search.** Before its first search, a server asks whether it may search and with which
  provider (`metadata.kind` is `websearch.provider`). The run cancels this form, logs a warning that says how to allow
  searches, and goes on: the model reads "Web search cancelled" as the tool's result, also in a subagent and in a
  script. The CLI fails there. An application would otherwise fail on a new server as soon as its model wants to search,
  and only the search needs the answer. The run never allows it by itself: OpenCode keeps that answer for the whole
  server, and later searches would go to a service outside without a question.

**A form of an MCP server** belongs to no session. OpenCode names the server and the directory, but not the call
that caused it (`core/src/mcp/index.ts`). The run therefore asks the server when such a form comes: the callback
gets it only while a session of this run, in the form's directory, calls a tool of that MCP server, also in a
script (Code Mode). OpenCode tells with a delay what a script calls (`session.tool.progress`). So for each script that
works when the form comes, the run looks once more at its next event: that has a call which caused the form, and a later
call did not cause it. Only a script that went to the background does not tell what it calls, and then every server's
form counts. That needs the experimental `full_codemode`.

Limits:

- Two runs that call the same MCP server in the same directory at the same moment both get the form. The first
  answer counts.
- **Two servers whose names begin alike.** The tool `shop_eu_order` can be `order` of the server `shop_eu` or `eu_order` of
  `shop`, and OpenCode does not say which. A form of `shop_eu` counts as the run's, because the longest name is nearly
  always the right one. A form of `shop` does so only when no other session in the directory calls something that fits
  `shop`. Otherwise the run leaves it to other clients and logs a warning with both names. A script in the background of
  another session is not seen.
- Without a callback, and in an OpenCode workspace, which the API cannot name there, the run leaves an MCP
  server's form alone. It waits until somebody answers the form or the caller cancels. The CLI cancels it only
  on a server that it started itself.
- The run reads no events while the callback runs. It does not notice that another client has answered
  meanwhile, and the callback's late answer is ignored.
- OpenCode's own subagents, `general` and `explore`, may not ask questions unless a permission rule allows
  `question`.

## The session's configuration

A new session gets all options when it is created. Each run sets these again, so a continued session has them
too, also when somebody else created it or used it in between:

- **`Directory`**, first, because the rest belongs to a directory. The run moves a continued session only when
  the directory belongs to another project; see below.
- **`Agent`, then `Model`**, in the order of the CLI. The session keeps them after the run. An option that is
  not set leaves the session as it is. OpenCode accepts a name that it does not know, and the run then fails
  with OpenCode's message.
- **`McpServers`**, in the session's own directory. OpenCode ignores a server that it already has with the
  same configuration, also one that failed. After a restart it has none of them, so the next run adds them
  again.
- **`Permissions`**. The last rule that matches decides, so the run puts the application's rules after the ones
  that the session has. They win, and no other rule is lost. It writes nothing when they are there already, and
  it leaves out an earlier copy of a rule that comes again later, so two agents that take turns do not make the
  list grow. Two agents with different rules or functions still write once in each run. The rules stay in the
  session, for its other clients too. A subagent has the rules that the session had when the subagent started.

`Title` counts only for a new session.

**When a continued session moves.** In the same project the session stays where it is, also when the option names
another subdirectory. OpenCode tells the model to move its session into a worktree that it created
(`core/src/tool/plugin/opencode.ts` 110–112), and a run that always followed the option would take the session out
of its worktree again. OpenCode's ACP adapter has the same rule (`cli/src/acp/service.ts` 100–114); for another
project it answers with an error, while this run moves the session, as Microsoft's provider changes the directory.
Every directory outside a repository is a project of its own for OpenCode, so between those the session does
move.

- A move is permanent, and OpenCode takes the subagents along that are in the session's directory. The run does
  not wait for the move of a busy subagent.
- When the session is busy with other work, OpenCode moves it after that work, and the run waits before it reads
  any event. When that work is interrupted, OpenCode leaves the move in the queue, so the run asks once more and
  then fails. A run that is cancelled while it waits does not take the move back.
- A directory that does not exist or a relative path fails the run. OpenCode compares a path in its own spelling,
  so another slash or a last separator makes no difference, and neither does upper or lower case in a Windows
  path.

An MCP server that an application adds belongs to a directory, because OpenCode's API adds one only there.
With `McpServersPerSession` the bridge keeps it to one session: [MCP servers of one session](#mcp-servers-of-one-session). Without it, this is a difference from Microsoft's
provider, approved on 2026-12-22, and it has consequences:

- Every session in the directory can use the server. The run never removes it, because another session can be
  using it.
- A server with the same name is replaced, also one from the OpenCode configuration. Two agents that use one
  directory need different names for different servers.
- The run waits while OpenCode starts a new server, for a silent one longer than its startup timeout: 11
  seconds with a timeout of 4. OpenCode starts several new servers one after another, so their waits add up.
- OpenCode reports success also when a server cannot start or needs a sign-in. The run reads the list
  afterwards, logs a warning, and goes on without those tools, as OpenCode's ACP adapter does. The warning
  leaves out OpenCode's reason, which can repeat the configured URL or the server's own output, and with them
  a key. `client.McpServers.ListMcpServersAsync` returns it.
- A session in an OpenCode workspace does not get the servers, because OpenCode's API lets a client name only
  the directory.
- The tools run without asking, like most of OpenCode's own tools, unless a permission rule such as `ask` on
  `docs_*` says otherwise.

OpenCode reads skills and custom agents from `.opencode/skills`, `.claude/skills`, `.agents/skills` and
`.opencode/agents` in the session's directory and its parents, and from `skills` and `agents` in the project's
and the user's configuration, and notices a change without a restart. An application that starts the server
itself can also give them in the server's configuration. The options `Skills` and `Agents` add some for the
agent's sessions only: [The application's skills and agents](#the-applications-skills-and-agents). An MCP server
can serve skills too, also one from `McpServers`.

### What OpenCode can do beside a run

These abilities of OpenCode have no option here. The application uses the SDK's client with the `SessionId` of
its `OpenCodeAgentSession`. A new session gets its ID in the first run; to prepare a session before that, create
it with the client and pass its ID to `CreateSessionAsync`.

| Ability | How |
|---|---|
| Environment variables for the session's shell commands | `SetEnvironmentAsync` before the run. They replace the server's whole environment for these commands, so include `PATH`. OpenCode still sets its own values for commands that nobody watches, such as `TERM` and `PAGER`. They count only on the server's own machine, a subagent does not get them, and a restart of the server loses them |
| Metadata, archive and a new title of a session | `UpdateAsync`. New metadata replaces the old. The option `Title` counts only for a new session |
| A skill for the next prompt | Name it in the message, and the model can load it. To give the model its text in any case, call the experimental `ActivateSessionSkillAsync` with `Resume = false` while the session is idle; the model then does not learn where the skill's other files are. `ListSkillsAsync` has the skill's ID and needs the session's directory as `Location` |
| A subagent for the next prompt | Write `@name` in the message. OpenCode gives the model only this text, also when a client attaches the agent to the prompt |
| A command | Not through a run. `RunCommandAsync` runs it in the session, and an answer to it is not in a response. A message that starts with `/name` is only text |
| Metadata of a single prompt | Not through a run. `PromptAsync` takes it, and starts a turn of its own |

## The application's functions

`tools` are functions that run in the application's process. OpenCode reaches them through the SDK's
client-hosted MCP connection, which each run opens and closes.

- OpenCode offers the functions of a connection to every session in the directory and puts the
  connection's name before the function's. Each session has its own connection name, `app_` and ten
  characters made from the session ID, so concurrent runs do not mix. The updates show the function's
  own name.
- Only the run's session and the sessions below it, its subagents, can call the functions. Another
  session in the directory gets an error when it calls one. The bridge takes them out of what its model
  reads; without the bridge, and in Code Mode, that model sees them while the run lasts and calls them, too.
- A function can return text and images. The SDK's client-hosted connection has only these two, and so has
  OpenCode's own client library. The server takes more on such a connection: it reads audio, embedded files
  and resource links there as from every MCP server.
- A function that throws returns `Error: Function failed.`, and the exception goes to the log: its text can
  hold what the model must not see. A run that ends cancels the functions that still run.
- `tools` takes `AIFunction`, where Microsoft's provider takes `AIFunctionDeclaration`. OpenCode runs the tool
  loop and waits for the function's result, so a declaration without code would have nothing to run. The options of
  one run take a declaration, because it [ends the run](#what-counts-for-one-run-only).

### Rules in the session

Before the prompt the run adds what is missing to the session's permission rules, after the
application's own:

- `execute: deny`. OpenCode normally gives the model one tool, `execute`, that runs a script which calls
  the MCP functions (Code Mode). With this rule the functions are the model's own tools, as in
  Microsoft's provider. In three tasks with 15 runs each way and GLM-5.4, the model needed one step less
  for each task and was right as often (43 of 45, and 44 of 45 with Code Mode). The price is a longer
  prompt, about 9,000 instead of 5,000 tokens for each step and mostly cached, because every tool is then
  listed, also those of all configured MCP servers. An application that wants Code Mode allows `execute`.
- `ask` for each `ApprovalRequiredAIFunction`. The request reaches the permission callback before the
  function runs. The last rule that matches decides, as in OpenCode: when that is the application's rule
  for the function, it wins, and the log gets a warning when it allows the function. A rule that allows
  or asks for every action (`*`) does not count: it says nothing about this function. One that denies
  every action does, so a function that the application closed stays closed. The rule that the run adds,
  also after an `ask` of the application, names the resource `?` and not `*`: OpenCode runs a scheduled
  script without asking anybody and then passes over an `ask` for every resource, but not over a narrower
  one, so the script gets a refusal.

The permission callback and the hooks get the function's own name, because they decide by it. OpenCode, an MCP server or
a plugin can have a tool or an action with the same name: everything that writes a file is an `edit`. A callback that
allows its function would then allow that one, too. OpenCode's name for the function has the connection's name in it, so
the run can tell them apart, also from a tool whose name differs only in case. It refuses the other one before anybody is asked, also in a hook, and logs a warning. Where
only `OnToolExecuteAfter` is set, the other one is over already, so its result or its error is withheld, and the model reads
whether it ran or failed. A list
of forbidden names for functions would not do: nobody knows the names of the MCP servers and plugins beforehand. Without
a callback or a hook the other one works as usual.

The rules stay in the session. They also apply to its later runs and to its other clients. A subagent
takes them over when it starts. One from before a rule was added cannot ask, so it is refused a function
that requires approval.

Limit: when a callback answers `always`, OpenCode saves that for the project and the function's name. The
name belongs to the session, so OpenCode does not ask again in it and its subagents, also in a later run.

### When the functions are ready

A connection's functions reach the model 45 to 490 milliseconds after it opened, and OpenCode tells
nobody when. The run reads the session's own prompt until it lists them, and only then sends the
prompt. The read leaves nothing in the session. After ten seconds the run fails. That also happens when a
rule of the OpenCode agent denies one of the functions, because OpenCode does not offer it then, and for an
agent name that OpenCode does not know. A function that the session's own rules deny is not served, and the
run does not wait for it.

With Code Mode the run asks a short helper session instead, because Code Mode names the functions in a
text that a continued session does not renew before its next step. The helper session has its own rules,
so with Code Mode a rule of the OpenCode agent does not fail the run; the model just does not have the
function. The run deletes the helper session on success, failure and cancellation. A process that is killed in that moment
leaves it behind, and so does a deletion that fails, which the log reports. Its title is "Waiting for an
agent's functions".

Limits:

- OpenCode gives a function ten minutes.
- A session in an OpenCode workspace does not get the functions, because OpenCode's API lets a client name
  only the directory. The run then fails after ten seconds.
- When the model moves the session to another directory, which OpenCode offers for worktrees, the functions
  are gone until the next run.
- Two runs in one session at the same time share the agent, the model, the instructions, the callbacks and,
  from the newest connection, the functions. Agents that differ in these need their own sessions, or one run after the
  other.
- After a server restart the connection comes back within about a second. A model step in between does
  not have the functions.

## Instructions

`instructions` go into the session as an instruction entry with the key `agent-framework`. OpenCode adds it to the
system prompt of a new session, and tells a continued one about the change with its next step. Each run sets it,
because another agent can have used the session in between. An agent without instructions leaves the entry as it is.

## Hooks

`OpenCodeHooks` has OpenCode's plugin hooks `tool.execute.before`, `tool.execute.after`, `permission.evaluate`,
`session.model.request`, `session.prompt`, `session.retry`, `session.experimental.idle` and `session.experimental.step`. They need a plugin inside the server, the bridge: `opencode-plugin/index.ts` in this
package. There are two ways to load it:

- **`AddAgentBridge()`** for a server that the application starts. It adds the plugin's folder beside the application to
  the `plugins` in the server's `OPENCODE_CONFIG_CONTENT`.
- **`InstallBridge`** for a server that runs already, also on another machine. When the bridge does not answer and
  OpenCode's list of plugins does not have it, the run writes it to
  `.opencode/plugins/opencode-agents-ai-bridge-<version>/` in the session's directory and waits for its answer. The
  server's file write is experimental in OpenCode. The folder stays, with a `.gitignore` of its own, and every session
  in that directory loads it. A server with its project configuration or its file watcher switched off does not find it.

The version is in the plugin's name, so applications with different versions of the bridge can share a server. An
installed copy is never changed, so every released change of the plugin gets a new version. Each version keeps its own
list of sessions. So a session that one version refuses after a crash stays refused also during a run with another
version, when both are loaded in its directory. A fork of the session or a restart of the server ends that, and the
bridge's text names both.

A run registers its session after the rules and before the prompt. The bridge then asks for that session and its
subagents, and only for the hooks that are set.

- **One open call.** The run keeps a call `next` open, and the bridge answers it with the next hook. A hook stays open
  until its `answer` has arrived. `next` names the hooks that have arrived already, so a lost response brings a hook
  again and no callback runs twice.
- **No answer means no.** A callback that throws, is cancelled, or gives an input without a value or an unknown effect refuses the call,
  withholds the result, denies the permission, refuses the prompt or stops the model request, which fails the run. `OnSessionRetry`,
  `OnSessionIdle` and `OnSessionStep` refuse nothing: without an answer OpenCode goes on by itself, and after a crash the session is free.
- **When the application is gone.** Without an open `next` for ten seconds the session and its subagents stay refused
  for exactly the things that the hooks were asked about: every tool for a hook of a tool or a permission, every
  prompt for `OnSessionPrompt`, and every model request for `OnSessionModelRequest`, `OnSessionContext` or an own endpoint. In the ten seconds a hook that is asked waits. The
  refusal lasts until the server restarts, because a script, a command or a subagent of the old run can go on in the
  background, and nothing tells the bridge for sure that none does. A run whose hooks ask about the same things works
  there as usual, and the refusal comes back after it. The same holds after a run that could not stop its work.
  - Without the application, a person goes on in a fork: it is a session of its own. When model requests are refused,
    the session itself does not even answer a plain question.
  - A break that ends in time is no crash: when the run can still stop its work, it releases the session.
  - So an application gives its agent sessions of its own, not one that people also use by hand.
- **The nearest application with the hook answers.** The bridge looks from the session upwards. A registration without the
  hook, or one whose application is gone, does not hide the one of a session above. What a gone one still refuses is
  refused first.
- **In every directory.** OpenCode loads a plugin once for each directory. The bridge keeps its registrations for the
  whole server process, so a copy in another directory knows them, also after the plugin was loaded again. The model,
  another session, another client or a person can move the session, also together with its parent. The run then looks
  where its session, or a subagent, has landed. When the bridge does not answer there, the run fails and stops its
  work. A tool can start before that.
- **Where OpenCode really works on the session.** That can be a workspace, which OpenCode's API does not tell a client. So
  the prompt of a run with hooks names a skill that does not exist, and the bridge takes it out in its `prompt` hook.
  OpenCode runs that hook at the session's own place and before it looks up the skills. Without the bridge there it
  refuses the prompt, nothing runs, and the run fails with that reason. OpenCode's executable has no workspaces, only an
  application that embeds OpenCode can add them, so this was read in its source and not tried in one.
- **The end of a run.** The hooks stay until the run has stopped its work on the server and the session is idle. A hook
  that still waits then is refused first, because OpenCode waits for it. A run with hooks stops its background jobs
  also after a failed turn, where a run without hooks leaves them running: nobody would answer their hooks any more.
  This also stops a turn that another client started in the same session after the failed one. A prompt of that client
  that still waits starts only with the session's next prompt.
- **One run with hooks at a time in a session.** A second one takes over, and the first one fails. The hooks are asked for
  all that happens in the session while the run lasts, also for the work of another client.

What the hooks see:

- The application's own function has its own name, also as the action of a permission. Something else in OpenCode that has
  this name is refused ([Rules in the session](#rules-in-the-session)).
- A changed `Input` is what the tool runs with and what the permission is checked for. The stored call and the
  run's updates keep the model's input.
- The model reads `Content` of a result, and a script of Code Mode gets `Output`, so both can hold a secret. OpenCode
  writes the output of a shell command also to a file on the server, which no hook changes.
- A script gets the cause of a failed call and the model the tool's own message. The hook gets the one that is used.
- `OnPermissionEvaluate` is not asked when a rule denies the action already.
- `OnSessionPrompt` gets a prompt before OpenCode stores it. It does not see what the package adds to the run's own one: the
  skill that proves the bridge, and the request for the answer of `RunAsync<T>`. The bridge refuses a prompt by a skill
  that does not exist. Its name is the reason and a random part, so that no real skill can have it. An exception in OpenCode's hook would reach the caller as "Server
  failed to handle the request", and end the turn of a model that prompts a subagent. OpenCode puts a line of its own
  before a subagent's first prompt.
- `OnSessionContext` gets the request of a step as OpenCode has built it, and the model gets what the hook leaves. The bridge sends the JSON of it and gets
  back only those of the four parts whose text the hook has changed; a part that is missing in the answer stays as OpenCode has it. OpenCode has an
  image of the user as an object with methods, so that stays in the plugin, and the application gets a reference with its type; an image in a tool's
  result is there with its bytes. The hook cannot rename a tool: OpenCode knows one again by
  the object of its definition or by its name. The bridge puts the changes into the same objects, so that a tool stays which another plugin has renamed. It ignores a wrong part of the system prompt, and
  a wrong message fails the run. Neither harms other sessions.
- **What `OnSessionContext` does not get.** OpenCode asks other hooks before it compacts a conversation, writes a title or answers `generate`, and these requests carry
  the original. That is OpenCode's own division, and the package keeps to it. `OnSessionModelRequest` is asked about all of them and can refuse by `Kind`. A
  refused title changes nothing for the run. After a refused compaction the run fails with the hook's message, and each later run in the session tries to compact
  first and fails the same way (tried on 2.6.7).
- `OnSessionRetry` is asked for each failed request of a turn or a compaction, not for the title. It is not asked about a
  request that is too large, a certificate that fails, or OpenCode's last attempt.
- `OnSessionIdle` is asked when a session has nothing more to do, not after a failure or an interruption. A message that
  it adds belongs to the same run, and `RunAsync<T>` returns the last answer. OpenCode has no limit for this, and each
  message sets the step counter of the agent back; its own goal plugin stops after 50 rounds, or after three without progress.
- `OnSessionStep` is asked before each step, and once more when OpenCode has compacted the session inside a step. Its
  messages go into the history, before the prompt that the step delivers, and are no part of the response.
- OpenCode accepts the name of a hook that it does not know without an error, and never calls it. So when a later version
  renames an experimental hook, the run does not fail, and only the server tests with that version show it.

Limits. OpenCode promises no protection by hooks, and its `SECURITY.md` calls the permission rules no isolation
either. The guide on permissions and hooks says what an application can rely on. Rules hold more than hooks: OpenCode enforces them itself,
and a subagent, a session that the model creates and a fork have them too.

- **Other sessions.** The model can create or prompt another session (`opencode_session_create`,
  `opencode_session_prompt`), and an automation can run later. The hook sees only the call that starts it. Such a session
  can also move this one away from its hooks. An application that relies on its hooks denies these tools with a rule.
- **Without a tool call.** A script calls web addresses with `fetch`, and with OpenCode's experimental `full_codemode` it
  reads and writes files; only `OnPermissionEvaluate` is asked for these. With the experimental `opencode_api` it can
  call OpenCode's own API, and with it change everything that a client can.
- **In the background.** OpenCode puts what a command prints there into the session as a message, not as a result. A slow
  command goes there by itself after two minutes. `OnToolExecuteAfter` does not get it, and `OnSessionContext` can only take it out of each request.
- **Plugins and configuration.** One in the project, in a folder above it or in the user's configuration folder can switch
  the bridge off; a plugin with the same ID wins over the one from `AddAgentBridge()`. After a change there, and after the
  update of a plugin, OpenCode loads its plugins again and has no hooks for a moment: new calls wait, but a call or a
  script that is running can go on without them.
- **The first directory.** The run talks to the bridge through the directory in which it started. When the model leaves it
  and deletes it, the run can end with an error, and the session's tools are refused.
- **Another client** with the server's password can register and answer, as it can change the session's rules.
- **.NET Framework** allows two connections for each server by default, and the event stream and `next` take both. The
  SDK lifts the limit for its own handler. An application that gives the SDK its own `HttpHandler` raises it itself.

## The application's own model endpoint

`Providers` is a dictionary by provider ID, as `providers` in OpenCode's configuration, and `Model` selects from it. The
bridge adds each provider in OpenCode's memory, with an address at which nothing answers and without a key. Before each
model request of the session and its subagents it asks the run, which gives the address, the key and the headers. So
OpenCode's API, its events and its files never have the key and the headers, and the address only in an error: when the
endpoint refuses a request without a text, OpenCode names the address without its query. That error is in the session,
in the events and in the log. When the endpoint refuses with a text, OpenCode keeps that text, also when the
endpoint repeats the key in it. Then `OnSessionModelRequest` runs, if it is set.

- **The key goes only to its own provider.** Before each request the bridge compares the provider and its models with
  what it has added. Another provider of the same ID, in a directory to which the session was moved, is a different
  one. And an entry of that ID that comes into the configuration later does not replace the application's provider,
  OpenCode changes it, for example by a key. In both cases the request is refused: that key would go to the
  application's address. One case stays open: such an entry that OpenCode has read and that is taken back before the
  comparison, within one request.
- **No key of the server goes to the application's address.** The bridge's provider says `apiKey: false`, because some
  of OpenCode's packages take a key from the environment otherwise. It has an integration ID of its own, because
  OpenCode attaches a login that has the provider's ID. That ID is new in each server process: OpenCode stores a login under
  any name, so somebody could have stored one under a fixed ID. And only a closed list of packages is allowed, the ones for
  OpenAI, Anthropic, Google, Azure and compatible endpoints: another package, or one that OpenCode adds later, can use
  a login in its own way, as `amazon-bedrock` and `google-vertex` do. For these, the way is a provider in the server's
  configuration, with `OnSessionModelRequest`. A hook that gives such a provider another address sends the server's
  key there.
- **The server's policy holds.** The bridge stands before OpenCode's configuration and its policy, so a rule for
  `provider.use` that forbids the ID removes the application's provider. The run then fails, and nothing is sent.
- **A taken ID.** Before it adds a provider, with the prompt or with the next step in another directory, the bridge
  asks OpenCode whether the ID exists. It adds only the providers of the run whose session works there, so no other
  directory gets them. When the ID exists, the run fails and the other provider stays as it is. An ID for which the
  server knows a login counts as taken too: OpenCode's own plugins find their provider by its name, and the one for
  `azure` adds the server's token to its requests.
- **Another run with the same ID** may use another address and another key, because each session gets its own. With
  another package or other models it fails while the first run lasts, because OpenCode has one list for the directory.
- **After the run,** and about ten seconds after a crash of the application, the provider is gone, and OpenCode tells a
  session that names it that the model is not available. The same holds in another directory to which the session was moved.
- **The key's header** is the one of the package: `Authorization: Bearer` for `openai-compatible` and `openai`,
  `x-api-key` for `anthropic-compatible`, `anthropic` and `azure/messages`, `x-goog-api-key` for `google`, and
  `api-key` for the rest of `azure`. A server test compares it with what OpenCode sends for a provider of its
  configuration. `Headers` come after it.
- **A model's fields.** Passed on are `ModelId`, `Name`, `Family`, `Compatibility`, `Body`, `Capabilities`, `Cost`,
  `Limit`, `Variants` and the open fields of `Settings`. A field that is not passed on fails the run before the prompt
  and is named: OpenCode computes some with code that a plugin cannot call, and its API would show a header or a key.
  `Variants` name the efforts of a reasoning model, and `ModelRef.Variant` selects one.
- **After a move** to a directory without the bridge, a request can go out before the run notices. With an own endpoint
  it reaches nobody. With a provider of the server's configuration it goes out without what the hook adds.

## The application's skills and agents

`Skills` is a list of folders on the application's machine, as `skills` in OpenCode's configuration, and `Agents` a
dictionary by agent ID, as `agents` there. OpenCode's HTTP API has no request that adds one, so the bridge adds them in
OpenCode's memory: in the directory where the run's session works, for as long as the run lasts.

OpenCode has one list of skills and one of agents for a directory. So the bridge keeps them away from other sessions:

- **Rules.** Every agent of the directory gets a rule that denies the application's skills and subagents, and the
  run's session gets one that allows them. A subagent has the rules of its session too. OpenCode leaves a denied skill
  out of the list that the model reads, and refuses a call by name. The session's rule goes
  [when the run ends](#the-rules-for-what-a-run-adds). The model of another session can get to know them while the run lasts, but not use them, when that session has a rule of its own to allow
  everything, is a fork of the run's session, or still has the rule of an earlier run for the same ID. The bridge refuses each use by a session that does
  not belong to the run. It looks at the session only when an action names something that a run has added; without that it answers at once.
- **The list of subagents.** OpenCode writes the subagents into the description of its tool `subagent`, and looks only at
  the agent's rules for that. So the bridge adds the lines for the run's session itself, in OpenCode's own form: no
  `Primary` and no `Hidden` one, and OpenCode's sentence when there is no `Description`.
- **New sessions.** Without `default_agent` and without `build`, OpenCode starts a session with the first agent of its
  list that a person can select. The application's agents stand at the end of the list, so that this stays the same
  one. Only where no other agent can be selected, and OpenCode has none to start with, it takes the application's. It
  also does when `default_agent` names an agent that only the application brings.
- **What stays visible.** OpenCode's API and its lists show the skills and agents to everybody in the directory, with
  `System` and the skill's text, and a person can choose one by hand. So can a model that knows an agent's name, for a new
  session: `opencode_session_create` does not ask the rules for subagents. OpenCode has no place for something that only
  one session can see. They are gone when the run has ended, and about ten seconds after a crash of the application.
  The same holds in another directory to which the session was moved.

What an application can expect of them:

- **The user's rules.** Rules for all agents in OpenCode's configuration hold for the application's agents, and the
  agent's own `Permissions` come after them. The rule that allows a skill is one of the session, which comes last, so
  a rule of the user against all skills does not stop the application's. OpenCode's policy for `skill.use` does.
- **An ID is a pattern in OpenCode's rules.** So `*` and `?` in one are refused, because its rules would hold for
  others too. On Windows, OpenCode's rules ignore upper and lower case. So two IDs that differ only in that count as
  the same one, on every system.
- **A taken ID.** When the directory has a skill or an agent of that ID, the run fails before the prompt and names it. The
  session then has the rules of before the run, because the application's would open the other one. The
  same holds for one that the policy forbids. When only the answer to the prompt is lost, the application's own rules stay: OpenCode can have the prompt, and its
  turn must not go on without them. The bridge asks again before each step, and compares what OpenCode has with
  what it has added. So when somebody adds a skill or an agent of that ID during the run, theirs counts from then on, and
  the run fails. Two runs in one directory can use the same ID at the same time only
  with the same content.
- **A skill's file.** The package finds the files as OpenCode does and sends their text. The bridge reads the front matter
  with the YAML reader of OpenCode's runtime, also with a colon in a value without quotes. When the server finds the
  same file at the same path, the model can read the files beside it. Otherwise it gets the skill's text only. OpenCode
  skips a file that it cannot read. Here the run fails and says why.
- **An agent's fields.** `Disabled` and `Request.Headers` are refused: OpenCode's API would show a header. A `Mode`, an
  effect or a number of `Steps` that OpenCode does not know is refused too: OpenCode could not show its list of agents to
  anybody then. So is a rule for a path that begins with `~` or `$HOME`, except for `shell`: OpenCode replaces these only
  in its configuration, and a rule that never matches would allow what it should deny. `Request.Body` is passed on, but
  OpenCode 2.6.7 itself does not use the one of an agent.
- **The session's agent.** `Agent` can name one of them. OpenCode keeps the name in the session, so between two runs, and
  after the last one, another client gets "Agent not found" there until it selects another agent. A run whose session is
  moved to another directory ends with that error too: OpenCode looks for the agent there before it asks a plugin. An
  application that wants to prevent this denies `opencode_session_move` with a rule.
- **When OpenCode loads its plugins again** during a run, the session's agent and the providers are there at once. The
  skills and the subagents are back with the run's next step, when the bridge can put its rules behind the
  configuration again.

## MCP servers of one session

With `McpServersPerSession` the bridge adds the servers as it adds skills and agents. As there, a session with rules that allow them can get to know the
names and descriptions of their tools and the instructions of the servers, but not use them.

- **What is denied to others:** a server's tools, its resources, events and skills. The instructions go with the tools: a session that sees a tool gets them, too. OpenCode checks a list of all
  resources as one, so a rule would refuse others the whole list; the bridge takes the server's rows out of the result. It also withholds a resource
  and a list of events that somebody has allowed before the server was there, because OpenCode does not ask again. The rules come
  before the server starts and go after it has ended, also after a crash of the application.
- **The user's rules.** The rules that allow a server are the session's, which come after those of the agent. So OpenCode does not ask before a tool of
  the server runs, a resource is read or a skill is loaded, also when its configuration says `ask` for everything. The application's own `Permissions` come
  later still: with `Ask` for `shop_*`, OpenCode asks again before each tool of `shop` (tried on 2.6.7).
- **A sign-in.** OpenCode registers a remote server for OAuth unless it says `oauth: false`, and keeps the token in the server's store, under the name and the address
  (`core/src/mcp/index.ts` 594–615). The next server with both uses it, also in the run of another user (tried on 2.6.7). So the run sends `oauth: false` when the application sets
  neither `OAuth` nor `Identity`. Then nothing is stored and nothing stored is used, and a server that answers 401 gives a warning. With `OAuth`, all sessions share the account.
- **What stays visible:** the server's name and state, and its prompts as commands. OpenCode checks no permission for a command, and a plugin
  cannot remove one. So another session can start it during the run, and its text comes from the application's server. In the same way a person or another client
  can attach one of the server's skills to a prompt by its ID. No model does that by itself.
- **Names.** The rule for the tools of `shop` is `shop_*`. So the run fails when that would hold for the tools of somebody else, for example those of
  a server `shop_eu`. Your `shop_eu` beside a server `shop` works, unless that one has a tool such as `eu_pay`. The bridge asks again before each step.
- **A server that somebody adds to the configuration under the same name** during the run takes the place of the run's one at once. The run ends with its next step.
  Until then the bridge refuses each use, also by a script that goes on: it looks each time whether OpenCode still has what the run has added. Only a call that OpenCode sends in the moment after that look reaches the other server. The same look holds for skills and agents (tried on 2.6.7).
- **When OpenCode loads its plugins again** during a run, the server ends and starts anew with the run's next step. OpenCode has read the list of
  tools before that, so in this one step the model does not have the server's tools: a call fails with "No tool named", and the next step has them.

## The rules for what a run adds

The session's rules that allow the run's servers, skills and agents would also hold for the user's own of the same name, and the user's `ask` would not
count. So they last only as long as the run.

- **The order.** The run stops what still works, takes the rules back, and then lets the bridge release the names. Until then a name is taken: another
  run is refused when it adds something else under it, and the bridge denies an entry that appears with it. In the other order the rule would be there for a moment while the name is free.
- **What the session has afterwards** are the rules that it would have without the additions. An equal rule that it had before, or that is in
  `Permissions`, stays. So do rules that another client has added during the run. When that client has changed the order, an equal rule from before goes to the front,
  where it beats no other one.
- **Another client at the same moment.** OpenCode takes the whole list and has no way to change one rule. So a rule that another client writes between the run's
  read and its write is lost.
- **Where they stay.** In the session of a run whose application crashed or lost the server: a later run cannot tell them from the user's own. And in the
  sessions that have copied them, those of subagents and forks. OpenCode copies the rules when it creates a subagent's session and never again
  (`core/src/session.ts` 351), so without its copy, a subagent that the next run continues could not use the application's skills and servers.

## An answer in a form

`AgentRunOptions.ResponseFormat` with JSON, and with it the framework's `RunAsync<T>`, gives an answer in the form of
a schema. OpenCode's API takes no form for an answer. Its own way to get one from an agent that a script starts is a
tool, `structured_output`, and this package does the same with a function of the run.

- **The function.** The run offers `structured_output` beside the application's functions, with the schema as its
  input, and adds to the prompt that the model shall call it once at the end. With a function of the application of
  that name, it is `structured_output_2`. In a session with Code Mode the model calls it in a script, so the run does
  not switch Code Mode off for it. A model did as well with that as with a tool of its own, and one step of the
  session had fewer tokens (tried 2026-12-23).
- **The check.** The package checks the input itself, because OpenCode checks nothing of it, without a word, when the
  schema has a `$ref` to a type that contains the reference, a `pattern` or a `not`. .NET writes a `pattern` for every
  `TimeSpan`. A schema with a word that is not checked fails the run before the prompt. The words are those that .NET
  writes, and `format` is checked for dates, times, `uuid` and `uri`. For a list the framework puts the schema into an
  object and leaves its references as they were; the package corrects them.
- **No answer that fits.** The model gets the errors as the function's result. When its turn ends without an answer,
  one more prompt asks for it, as OpenCode does it. Then the run fails, and the session stays usable.
- **The response.** The framework reads `Result` from the text of all messages together. So the answer is the only
  `TextContent`, in the last update, and the model's other text is `TextReasoningContent`. The call of the function
  and its result are left out.
- **Nobody else is asked.** The function is no tool of the application. No permission callback and no hook is asked
  about it, except for the script that calls it. Only a call of the run's own session counts; a subagent gets an
  error.
- **A session that denies everything** gets a rule that allows exactly this function, and the run takes back this one rule at its
  end. After a crash the rule stays until the next run of this kind in the session. It names a function that no other
  session has.

## Files in a tool result

`Result` of a `FunctionResultContent` is the text that the tool returned. Its images and files are in
`AdditionalProperties["Files"]` of the same content, an `IReadOnlyList<AIContent>` that is missing when there are
none. Microsoft's provider gives the text only.

- OpenCode's own tools, MCP servers and functions send the bytes, and those are `DataContent`. A link is
  `UriContent`: a `media:` reference, which comes from the stored messages when OpenCode stores media that way and
  the client asks for references, or another address that a plugin's tool returns.
- A file is left out when its media type is not valid, or when its address is neither base64 data nor an
  absolute URI. `RawRepresentation` has all of them.
- The files are not contents of the message. There they would be what the agent says: MAF's hosted chat endpoint
  sends a `DataContent` to its remote caller as an answer, and the next OpenCode agent of a workflow would get
  it as an attachment. `Result` is not a list of contents either, although the tools of the C# MCP SDK can
  return one: whoever reads the result as text would get the name of a type, and OpenAI's chat client would send
  the bytes as text.
- So no other agent gets the files by itself. State that is saved and restored has them as JSON.

## Usage and time

- `InputTokenCount` contains the cached input and the cache writes, and `OutputTokenCount` contains
  the reasoning, as MAF counts them; OpenCode reports them separately. Cached input and reasoning have
  their own MAF fields, and `AdditionalCounts["CacheWriteTokens"]` has the cache writes.
- `AdditionalProperties["Cost"]` of the message in which a model step ended is what that step cost in
  dollars, as OpenCode recorded it. Microsoft's provider rounds the cost to a whole number among the
  token counts, which would lose it here.
- A failed step counts when the model had answered, for example before a refused permission. The work of
  subagents is not counted.
- `FinishReason` is why a model step ended; the response has the one of the last step. A step that failed
  or was interrupted has `error`, as OpenCode stores it, except when the model's provider filtered the
  answer. Microsoft's provider gives no reason. MAF spells `tool-calls` and `content-filter` with an
  underscore; every other reason, `unknown` too, is passed on as OpenCode reports it. After `length`
  OpenCode lets the model go on, twice in a row at most, so a complete answer ends with another reason.
- `CreatedAt` is the time at which OpenCode recorded the event. Updates for a few
  short-lived events, such as a tool's progress, have none: the SDK exposes their time only per type.

## A lost connection

The SDK reconnects by itself, and a second `server.connected` tells the run that events may be missing.
The CLI ends there; the run goes on, because the gap would lose the answer.

- The run answers the requests and forms that are pending at the session's location. It then reads the
  session's inbox and after that the stored messages back to its prompt, and follows them by the same
  rules as live events. A message moves from the inbox to the stored messages in one step, so this order
  cannot miss it. A notice that waits in the inbox opens the response when it is delivered, also when the
  event that announced it was lost.
- A part that was open during the gap comes as a whole when it ends; a part that starts afterwards
  streams normally. Nothing comes twice. When the stored text does not continue what was already
  returned, for example after a retried step, the rest is left out, as in the CLI.
- Events of an earlier turn that arrive after the stored messages opened the response are skipped.
- After six failed attempts in a row, about 5 to 15 seconds after the drop, the run throws. The session
  can continue when the server is back. When the network disappears without closing the connection, the
  SDK notices it only after 45 seconds.
- An event stream that ends or fails before a check found nothing left fails the run. The SDK holds at
  most 4,096 unread events; the run reads them at once into its own queue.

Limit: subagents whose job events were lost. A subagent whose job started and ended during the gap is not
known, and neither is a subagent that such a subagent started. The run does not wait when one of them works
again after its report.

**Work that died with the server.** A managed OpenCode service resumes its work after a restart. A plain
`opencode serve` never does, but lists the jobs as `running` and sends no event for them. The run cannot see
which one it talks to, and an idle session proves nothing at first: a service resumed a turn 116 to 231
milliseconds after its first answer, and subagents after up to 2.8 seconds. So after every reconnect the run
looks for signs of life, once a second and 15 times:

- The session's turn and a subagent live when their session is active, a shell when OpenCode lists it in the
  directory of its session. One sign is enough. A turn that waits for a permission or for the next try of a model
  request is active, too, so a user who answers slowly does not lose the run.
- A turn without a sign fails the run, also when the prompt still waits in the queue. The caller can continue
  the session with a new run.
- A job without a sign gives a warning in the log, and the run ends without it. One that OpenCode does not list
  any more has ended regularly.
- When one of these requests fails, the search begins again. A server that starts refuses requests at first. When
  one of them fails for ever, the run waits until the caller cancels: it cannot know whether its work lives.

The CLI has no such case: its event stream does not connect again, so it fails at once.

Limit: a script, an image and a video show no sign of life. The run waits for one that died until the caller cancels.
And a service that needs more than 15 seconds to go on counts as dead.

Limit: a server that goes away during one of the run's own requests. That request fails, and the run ends with its
`OpenCodeTransportException`. Waiting for the reconnect instead is not safe: when only the request failed, the
event stream lives on, no reconnect comes, and the run would not end
([issue 51](https://github.com/opencode-dotnet/opencode-agents-ai/issues/51)).

## An answer that is fetched later

With `AllowBackgroundResponses`, `RunAsync` ends when OpenCode has the prompt. The token has the ID of the session, the ID of the prompt and the time
when OpenCode took it. OpenCode keeps everything else, and works without a client. A later run with the token does once what a run does after
[a lost connection](#a-lost-connection): it answers what waits, reads the inbox and the stored messages, and checks what is left.

- **Which agents.** Functions, hooks, model endpoints, skills, agents and MCP servers for one session live in the application, and so does everything that counts for
  one run only. While no run is there, OpenCode would reach none of it. Such a run waits for the whole answer, and the log names the reason once for an agent.
- **A question waits.** OpenCode has no time limit for one, and it does not close the directory of a session that waits (`core/src/permission.ts`,
  `core/src/location-activity.ts` 107–127). In an ordinary run a callback that fails declines the question, because the run ends. Here the work goes on, so the
  question stays open, and the caller gets the callback's own exception.
- **After a restart,** a managed service settles the open call as interrupted, and the model goes on. The old question is gone, and a new one can come (tried
  2026-12-26). A plain `opencode serve` does nothing, but lists shells and subagents as running for ever.
- **Alive or dead.** An active session is a sign of life, and the answer so far comes at once. Without one, the messages are read once more, because the turn can have ended in
  between. Then the search for signs of life begins that a run makes after a reconnect. A turn without one fails the call. A job without one gives a warning, and the
  answer is complete without it.
- **The end** is the same as that of a run, with one difference: a subagent that works again after its report is known only from the job list, because nobody has followed
  the events.
- **Cancelling** the later run does not stop the work, and neither does a failure on this side. A prompt that still waits when the call fails is taken back.
  An application stops the work with the SDK. One interrupt ends only the session's turn: a shell and a subagent go on, also when the turn was still open (tried
  2026-12-26). Their jobs have to be cancelled, and the report of a cancelled subagent wakes the session once more. An ordinary run does
  [all these steps](#when-a-run-stops-early) itself.
- **The usage** comes with the whole answer only, and the cost goes to the activity of that run. Otherwise each look would count the same tokens again.
- **A stream** ignores the wish and refuses a token. The framework wants a stream to go on exactly where it broke off, and nothing here keeps that place.

## Run activity

The run adds OpenCode's facts to the `Activity` that is current at its first pull. It never creates,
renames or ends one; MAF's `OpenTelemetryAgent` owns the invocation's span.

| Tag | Value |
|---|---|
| `gen_ai.conversation.id` | The OpenCode session ID |
| `gen_ai.response.model` | The model of the response's latest step |
| `opencode.model.provider_id` | That model's provider in OpenCode |
| `opencode.cost` | The sum of the step costs of the response, in dollars |

There are no paths, URLs, host names or contents in the tags.

## What counts for one run only

`AgentRunOptions` and the `ChatOptions` in `ChatClientAgentRunOptions` can give a run more than the agent has. Microsoft's Copilot
provider ignores them. Here they mean what they mean for the framework's own agent:

- **Functions** come beside the agent's own. The same name twice is an error.
- **Instructions** follow the agent's own. They name the functions as the caller does, but OpenCode puts the connection's name before
  each one, so one more line tells the model that name.
- **`ResponseFormat`** gives [an answer in a form](#an-answer-in-a-form). The one of the run wins over the one of the chat.
- **Afterwards** the session has the agent's own instructions again, and no rule that it got only for these functions. After a
  crash they stay: the instructions until the next run that has some, the rules until somebody removes them.

**A function that only the caller can carry out** has a declaration and no code. The framework hands over in this way, and a user
interface can have such functions, too.

1. OpenCode waits for a result, so the package gives one at once: the application has the call, and the model shall end its turn.
2. The run ends with that step of the model. Its other tools have ended then, too, and their results and the tokens have arrived.
   OpenCode begins the next request in the same moment, and the run [stops it](#when-a-run-stops-early), together with everything in the
   background. OpenCode stores no tokens for that request. It can end a turn after a tool itself, but only for an
   agent that one of its scripts started (`core/src/session/runner/llm.ts` 348–351, 410); other ways were not looked for.
3. The caller gets the call as the last content, without a result. The package's own call is left out, as that of the typed answer.
4. The next run in the session brings the result as `FunctionResultContent`.

Like the function of the typed answer, it does nothing in the application. So no rule hides it, nobody is asked about it, and a
subagent cannot call it. Without functions of the application's own code the run still switches Code Mode off for it: a model
needed two more steps to find the function and to write a script (tried 2026-12-26).

**The reason for a handover** is an argument of the call, and the framework's workflow takes the call out of the conversation before
the next agent reads it. So the run writes the reason as text before the call, unless the model has just written the same.

**What does not count:** a `ContinuationToken` of another agent is refused with an exception before the run changes anything. A tool
that runs at the model's provider is refused, and so is a `ConversationId` that is not the run's session. The
model, its settings and whatever changes the framework's own client have no effect, and the log names each of them once
for an agent. `AllowMultipleToolCalls` is not among them, because every handover sets it.

## Behaviour copied from OpenCode

Each row was compared with OpenCode 2.6.7. `../engineering/workflow.md` ("When the OpenCode .NET SDK
moves") says when to do it again. Paths are below `packages/`; the CLI is
`cli/src/run/noninteractive.ts`.

| Behaviour | Source | Here |
|---|---|---|
| The agent, then the model, are selected before each prompt | CLI 241–242 | Same |
| MCP servers are added at the same time and never removed | `cli/src/acp/sessions.ts` 164–184 | Same, with a warning for one that is not usable. With `McpServersPerSession` they end with the run |
| A session belongs to the run when its parents lead to it | CLI 89–100 | Same; a failed lookup is not remembered |
| Requests and forms are answered before events are filtered by session | CLI 158–181 | Same |
| Pending requests and forms are read after the prompt is admitted | CLI 254–265 | Same |
| A question is cancelled with feedback, any other form fails the run | CLI 120–146 | Same, without forms that belong to no session. The question about the web search [cancels only that search](#forms-and-questions); its error is in `core/src/tool/plugin/websearch.ts` 109–110 |
| A rejection also settles the other requests of the same step | `core/src/permission.ts` 405–427 | OpenCode does it; a reply that comes later is ignored |
| Work belongs to the run when it started after the admission | CLI 195–211 | Same |
| Jobs, then queued messages, then running sessions; only sessions of the run's jobs | CLI 190–223 | Same, with the same two seconds for a queued message; a subagent is also known from its job's events |
| Persistent shells do not hold the run | CLI 204–207 | Same, and they are not stopped |
| Subagents always run in the background and announce their end | `core/src/tool/plugin/subagent.ts` 20–60, 206 | The run follows them |
| The end of a session is noted before the check reads anything | CLI 170–180, 271, 282 | Same; an end in a session that is not known yet repeats a check that is about to run |
| An error before the delivery counts only while the prompt stays queued | CLI 183–184, 275–277 | Same, and the run takes the prompt back |
| Cancelling takes the prompt back, interrupts, and stops the jobs | CLI 288–316 | Quietly, and it follows the session only while a subagent stops, so a finished subagent's report can get its turn before the next prompt. It also stops image and video jobs, which the CLI leaves running, and a subagent without a job, which the CLI does not find |
| The stored messages are read once more at the end and add only what is missing | CLI 274, 330, 373–387, 408–424, 629–673 | Same, with live text as it streams; not after a failed prompt turn, which ends the run at once |
| A tool's name comes from the start of its input, otherwise `tool` | CLI 560–566 | Same |
| A function's name is its connection's name, `_`, and its own name, with other characters than letters, digits, `_` and `-` replaced | `core/src/tool/mcp.ts` 26–28, `core/src/tool/runtime.ts` 403 | Same |
| A session stays in its directory when the given one is in the same project | `cli/src/acp/service.ts` 100–114 | Same; for another project ACP answers with an error, and the run moves the session |
| The last matching permission rule wins, and a rule of the session comes after those of its agent | `core/src/permission/policy.ts` 105–136 | The run adds its rules after the application's |
| Reading a session's prompt changes nothing in it | `core/src/session/context-usage.ts` 167–179 | The run waits for its functions with it |
| A provider of the configuration becomes a provider and its models | `core/src/config/plugin/provider.ts` 192–294 | The plugin builds the fields that are passed on in the same way, with the same defaults (`schema/src/model.ts` 203–220) |
| The header of a package's key | `ai/src/providers/*.ts`, `Provider.apiKey` | Same for the allowed packages |
| Text for a tool that was interrupted | `core/src/session/runner/llm.ts` 594 | Same, without the subagent's session ID |

## Experimental SDK declarations used by the provider

The SDK marks these as experimental: the job list and job cancellation, the session wait, the read of a
session's prompt, instruction entries, client-hosted functions, and adding an MCP server. The provider opts in at each use
with a pragma pair, never for a whole project. A test compares this list with the SDK's markers; review
the use when a marker changes.

```text
OpenCode.Sdk.OpenCodeClient.Experimental
OpenCode.Sdk.ExperimentalClient
OpenCode.Sdk.ExperimentalJobListRequest
OpenCode.Sdk.ExperimentalJobListResponse
OpenCode.Sdk.ExperimentalJobCancelRequest
OpenCode.Sdk.ExperimentalJobCancelResponse
OpenCode.Sdk.ExperimentalSessionWaitResponse
OpenCode.Sdk.ExperimentalSessionContextUsageRequest
OpenCode.Sdk.ExperimentalSessionContextUsageResponse
OpenCode.Sdk.Models.ExperimentalSessionInstructionsEntryPutRequest
OpenCode.Sdk.ExperimentalSessionInstructionsEntryPutResponse
OpenCode.Sdk.Models.ExperimentalMcpAddRequest
OpenCode.Sdk.ExperimentalMcpAddResponse
OpenCode.Sdk.ClientMcpConnection
OpenCode.Sdk.ClientMcpOptions
OpenCode.Sdk.ClientMcpTool
OpenCode.Sdk.ClientMcpToolContext
OpenCode.Sdk.ClientMcpToolResult
OpenCode.Sdk.ClientMcpContent
```
