# Testing Style — authoring tests

Date: 2026-12-22

Binding authorship style for every test in this repository. `quality-gates.md` owns the
current assurance posture and completion gates; operational build-out state belongs in
`../ROADMAP.md`. This document governs how tests are written inside that architecture and
applies `coding-style.md` to test code - test infrastructure is code and follows every rule
there.

## 1. A test protects the product

A test protects product behaviour or a failure that happened. If nobody can name what would
break unnoticed without it, do not write it, and delete it where it exists.

Prove every change, but do not keep every proof as a test. A new test stays only when it catches a
real defect that nothing else catches: not the compiler, an analyzer, a guard, an approved snapshot
or another test. "No new test" is a valid result when the pull request says how the change was
proven. When a test is needed:

- extend an existing test, or add a case to it, before writing a new one;
- test a behaviour at one layer, the cheapest one that shows the defect.

The last test for a distinct failure in one of these always stays:

- the public API and the contract of `AIAgent`;
- secrets and the user's own machine;
- permission replies: nothing runs that the caller did not allow, and no other session's request is
  answered;
- a run's own content and its end, never another prompt's, and cancellation and the release of
  resources;
- rare data that the server can send, such as an unknown event.

Keep a test that alone catches a product regression, whichever folder it lives in. Test a helper
directly only if it can silently give a wrong result, such as a gate that could pass without
checking anything, or has done so before. Otherwise the tests that use the helper fail when it
breaks.

Test setup is designed, reviewed, and refactored like product code — never accumulated
as copy-paste arrange blocks. The canonical shape is a scenario, context, and builder,
sized to need:

- **Inline scenarios are the default for small, one-off variations.** The shared scenario
  mechanism owns assembly (a fresh fake filesystem, owned run roots, launch inputs, and the
  context); the test supplies only a domain-aware builder action. A one-line variation does not
  earn a class and file.
- **Named scenario classes are promoted, not automatic.** A `sealed` scenario class earns
  one-concept/one-file status when at least one of these holds: the same arrangement is
  reused across test classes; setup is non-trivial (roughly more than five fluent
  statements, or an embedded fixture plus additional shaping); or the situation carries
  durable domain/landmark identity used across slices.
- **Domain-aware fluent builders.** Scenario state is expressed in domain verbs (an environment
  entry, an owned run directory), not raw file writes or dictionary
  edits scattered through test bodies. Builders compose over the canonical filesystem fake and
  follow coding-style rules (sealed, no tuple returns, no concrete-collection parameters);
  where they live follows the test layout below.
- **Grow on demand.** The scenario mechanism, context, and builder are the pattern; named
  scenarios, test hosts, and builder vocabulary grow only when a promotion/reuse signal
  fires. No speculative infrastructure, and no infrastructure duplication either: the
  second copy-paste of an arrange block first grows a reusable builder verb or preset;
  class promotion follows the rule above rather than file-count convention.

### Test layout

- A test mirrors its subject's source path with every `Internal` segment dropped.
  Test namespaces follow test folders, so a test folder named like a BCL type shadows it there:
  tests in such a folder qualify the BCL type. Two source types never project onto one test path.
- `OpenCode.Agents.AI.Tests` mirrors `src/OpenCode.Agents.AI/`.
- A helper or fixture used by one slice lives in that slice's `Support/` or `Fixtures/`. Helpers
  and fixtures used by several slices stay in the test project's root `Support/` and `Fixtures/`.
  Embedded fixtures retain their `Fixtures.` resource-name prefix through explicit `LogicalName`
  metadata. There is no separate test-support project and no shared test library.
  Exception: SdkExperimentalSurfaceTests embeds the canonical docs/architecture/agent-integration.md
  as Fixtures.AgentIntegration.md and reads that named resource directly; it does not copy the
  document into Fixtures or create a resource-loader helper. Other fixtures retain the
  fixture-folder and helper conventions.
- Where a test helper earns its own test (above), the mirror rule applies: `Support/X.cs` is
  tested in `Support/XTests.cs`. A subject with several test files keeps those files beside the
  subject.

## 2. Filesystem rule

**Testably supplies the repository's only filesystem double** through the shared
`System.IO.Abstractions.IFileSystem` contract (sealed decision; the independent TestableIO
analyzer enforces it wherever an abstractions assembly is referenced — even test code reaches
`Path` through `IFileSystem.Path`):

- Unit and contract tests: `Testably.Abstractions.Testing.MockFileSystem`, assembled
  through the scenario builders.
- Tests that run a real process or server, and full-artifact smoke tests:
  `Testably.Abstractions.RealFileSystem`.
- Raw `System.IO` never appears in test code, and no second filesystem fake is ever
  introduced — one canonical fake per repository. Fault injection decorates that fake: an
  NSubstitute `IFileSystem` that delegates to the Testably double and fails the chosen calls is
  the same fake with a failure, not a second one.
  Exception: a `StreamReader` over a `Stream` obtained from an embedded resource or from
  `IFileSystem` is permitted; filesystem acquisition remains through `IFileSystem`.
- Tests consume `IFileSystem` directly. Product code that touches the filesystem does so through
  an injected `IFileSystem` seam (`coding-style.md` §2), so its test double is the same fake.

## 3. Test data policy — no inline dumps

**Raw JSON/XML/string-literal dumps pasted inline in test methods are forbidden.** A
test body states *intent*; the data it runs on lives in one of three sanctioned homes:

1. **Embedded fixture files** — in the `Fixtures/` folder of the slice that uses them, or the test
   project's root `Fixtures/` when several slices share them, loaded through a resource-loader helper
   by name. The default for wire-shaped data:
   one small file per quirk, named for the construct it isolates, reviewable on its own.
   Exception: SdkExperimentalSurfaceTests embeds the canonical docs/architecture/agent-integration.md
   as Fixtures.AgentIntegration.md and reads that named resource directly; it does not copy the
   document into Fixtures or create a resource-loader helper. Other fixtures retain the
   fixture-folder and helper conventions.
2. **Typed builders** — for variation families where files would multiply: red tests
   composing a valid base plus exactly one offending construct through the builder. The
   variation reads as a domain statement in the test body, not as a diff between two
   pasted strings.
3. **Centralized constants** — small, single-file-scoped values in a static
   `<Domain>Data` class. Never the same literal repeated across test methods.

A short literal is acceptable only when the literal *is* the subject under test.
Data that describes structure always goes through 1 or 2.

Representative wire fixtures prove the behavior of the code that reads them, not protocol breadth.
Real observed frames are promoted into the fixture set when available. The protocol proof itself
comes from real exchanges with the running OpenCode server, not from fixtures. Documentation states
the observed fixture count rather than projecting completeness onto it.

## 4. Fakes and mocks

- **Substitute at seams only** (NSubstitute over interfaces, or over the OpenCode .NET SDK's documented mocking seam: its clients' protected constructors and virtual members). Records and
  pure classes are constructed, never mocked.
- **Never hand-build types you do not own** where a published contract can be exercised
  instead. This is the authorship side of the fakes-only-for-published-contracts posture
  (`quality-gates.md`).
- **No giant shared `TestBase`.** Shared behavior lives in scenario bases and small
  single-responsibility helpers; a base class accumulating unrelated conveniences is
  split like any other class (`coding-style.md` §1's red flags apply to test code).
- **If mocking hurts, fix the seam, not the test.** A painful mock setup means the
  production boundary is wrong — redesign the seam instead of layering test helpers
  over it.

## 5. TUnit mechanics

- Naming: `{Symbol}_Should_{Expected_Behavior}[_When_{Condition}]`. Symbol names stay intact as one
  token (`Parse`, `NuGet`); every other word is underscore-separated and starts with a capital.
  Test classes are `{Sut}Tests`, one class per file; promote a SUT to a folder with per-area test
  files only when it outgrows comfortable navigation.
- Data-driven cases use TUnit's `[Arguments]` rows on one test method, one row per case; a family
  that would repeat structure goes through a builder (§3).
- TUnit creates a fresh instance per test: setup belongs in the constructor or
  `[Before(Test)]`; no state carried between tests, no shared mutable fields.
- Assertions state intent in the test body. Behavior tests never snapshot; snapshot testing is
  reserved for the public API surface lock. The public API baseline test compares the shipped
  surface with its reviewed snapshot. A snapshot format change is reviewed as a complete diff;
  snapshot auto-accept fails the review rubric (`slop-review.md`).
- TUnit runs tests in parallel by default. Parallel keys and `[NotInParallel]` order tests inside
  one test application only, while the hosts of one run — one per target framework — run at the
  same time. A test class that starts real processes carries
  `[NotInParallel("processes")]`; every process test uses dynamic loopback ports and its own owned
  roots. When contention appears, run the applications one after another rather than widening a
  key. A test whose load a runner cannot carry beside other timed tests carries a category the
  documented gate runs in a pass of its own (`quality-gates.md`).
- A test releases every thread, handle and process it starts, directly or through a server it
  launches, and joins every reader it owns before it ends.
- A test does not block a thread-pool thread on a release that another pool item must perform; it
  holds the blocking side on a dedicated thread, unless the product itself runs that side on the
  pool.
- A proof that a path leaves nothing behind counts only what that path creates and compares it
  exactly: the processes it started, their handles, their listeners. A whole-process count is never
  the measure: it moves with the runtime's own thread churn, which no product path controls. A
  released listener is proven by its endpoint refusing connections, never by rebinding the exact
  ephemeral port, which races with other listeners. A wait before the count is for an asynchronous
  release the path starts and names, and for nothing else.

## 6. Owned processes are hermetic

A process test runs against an OpenCode server process its fixture owns, and that process may read
nothing the fixture did not put there. No test, and no developer running `dotnet test`, exports
anything to make that true; the fixture hands the boundary to the child process it starts. A test
never connects to, starts, stops or reuses the user's own OpenCode server process or shared OpenCode
service; a fixture that cannot own its server fails.

- **One environment policy.** An owned launch takes its environment from one place, the process
  owner in the test project's `Support/`. It launches the server in an owned empty run directory
  with an owned home, cache, configuration and temp root, and it clears inherited `OPENCODE_*`,
  `OTEL_*` and exporter, startup-hook and profiler variables before
  it adds the test's explicit inputs. It keeps the operating-system and runtime variables a launch
  needs and a loopback proxy bypass, and nothing of the user's secrets or global state. It drains
  standard error concurrently within a bound and records only redacted, selected lines.
  Explicit inputs override the scrubbed environment, but an explicit isolation-path variable is
  refused. The launch explicitly transfers an owned root: a direct child of the temporary directory
  whose name starts with `opencode-agents-ai-` and which contains the working directory. The owner
  refuses other roots before starting a process and deletes only that root. Home, config, cache and
  temp paths are assigned beneath it by the owner last. The direct owner diagnostic probes use the
  operating system's command interpreter; they never require an additional installed runtime.
- **Bounded diagnostic retention is not a drain limit.** The owner drains stderr through EOF even
  after it has retained 200 selected lines. Each selected line is limited to 2,000 characters;
  oversized lines carry a truncation marker. Selected lines are retained after sensitive token
  values and owned paths are redacted. A sensitive separator at the end of a token also redacts
  the next whitespace-separated token.
- **An OpenCode server process extends the boundary, never weakens it.** A fixture that starts one
  sets every variable and configuration root that could steer it at the developer's data inside
  the fixture's run root, refuses the launch while machine-wide configuration that no variable
  moves exists, keeps the run root where no repository or project configuration sits above it, and
  confirms that the server honoured the boundary before any test reaches it.
- **An owned process never outlives its fixture.** Teardown ends every process its test started and
  waits for each to be finished before it removes the run root: a process still running under a
  removed root recreates it and keeps running unowned. On Windows, `HasExited` can be true before a
  killed child has closed its files, so the public `Process.WaitForExitAsync(CancellationToken)`
  wait starts while the child runs, before any root deletion. The owner awaits it and keeps the
  `Process` instance alive until disposal, so its exit status remains readable. It uses no
  raw-handle wait. Teardown runs in
  `finally` or asynchronous disposal, after assertion failures too; it ends only owned children,
  finishes their readers and releases their files. Killing a process is a cleanup fallback, never
  an end-of-input success, and a cleanup assertion never runs after the ownership evidence it rests
  on is lost.
- **The event decides a verdict, never the clock.** The verdict rests on an event: the call result,
  the exit after end of input, the refused connection after stop, the healthy resource. A test
  whose verdict rests on a product bound passing, or not passing, runs that bound on a test-owned
  `TimeProvider` that moves only when the test moves it, and moves it only after the event the
  verdict rests on. Every other upper bound in a test is a hang guard: it decides no verdict, and
  only a hang reaches it.
- **A wrapper's deadline stays above the bound it wraps.** When a test helper wraps an operation
  that has its own named bound, the wrapper's deadline stays above that bound, so the named failure
  is the one reported. An outer guard exceeds the owned operation guards it contains.
- **Fail fast, never skip.** A missing build output is an instructive error, not a skipped test
  and never a fallback to another form of the product.

## 7. Anti-patterns (never)

- Inline data dumps (§3), or the same literal appearing in two test methods.
- Real file I/O in a unit or contract test; raw `System.IO` anywhere in tests.
  Exception: a `StreamReader` over a `Stream` obtained from an embedded resource or from
  `IFileSystem` is permitted; filesystem acquisition remains through `IFileSystem`.
- `Skip`. This document sanctions no skip mechanism; a missing prerequisite is an instructive
  failure (§6). A platform-gated leg is not a skip: it asserts the arm the platform can reach,
  names the branch it took, and both branches assert.
- Retrying, widening a bound for, or quarantining a flaky test. A flaky test is fixed at its root
  cause; a test is deleted only with evidence that its subject is gone, that another test proves
  the same thing, or that it protects nothing §1 names.
- A second filesystem fake, a resurrected retired helper, or infrastructure kept "just
  in case" — deleted code is recoverable from git.
- Testing library internals (MAF, the OpenCode .NET SDK, TUnit itself, the BCL)
  — test our rules at our boundaries.
  Exception: SdkExperimentalSurfaceTests may inspect only ExperimentalAttribute metadata and the
  OPENCODE001 diagnostic id on SDK declarations in the provider's canonical usage inventory; SDK
  implementation behavior remains outside this exception.

## 8. Mutation proofs

A change that adds or fixes a critical rule carries one mutation proof per rule. Invert or remove
the rule in product code, show that a named test or other check fails for the asserted reason, then
restore it. A proof counts only when:

1. the slice is committed, or the mutated file holds no other uncommitted edit; the restore is by a
   saved copy or `git checkout HEAD --`, and the diff is byte-identical afterwards;
2. the mutated tree builds, and the record says whether it builds under the full analyzer build or
   only with `RunAnalyzers=false`. A mutant the full build rejects for a semantic diagnostic (dead
   code, a tautology, an unused member, a nullable error) is recorded as unreachable through that
   rule ID, not as a kill. A mutant rejected only for its spelling is re-spelled in an analyzer-clean
   form;
3. every binary the test exercises was rebuilt, including the packages a package test inspects;
4. it fails on every target framework the rule ships on;
5. a test run that prints no total, or a total of 0, is not a result.

This product's critical rules:

- A session with an id is continued, not created again.
- The response contains the turns that the prompt and its background jobs' notices started, and no other turn. The run ends after a check finds no work left.
- A run answers its session's pending permission requests after the prompt is admitted, before it reads the turn.
- A tool result closes its call.
- With no callback a permission request is rejected.
- The callback's reply reaches OpenCode unchanged.
- A run that does not finish by itself takes its prompt back or stops its turn and jobs on the server.
- A run whose session stops before it takes the prompt throws.
- A question or a form of the run's own sessions never holds it.
- A reconnect recovers pending owned permission requests through one root-location list.
- A turn that the live stream missed is recovered from the stored messages after the exact prompt.
- Recovery does not duplicate semantic text, reasoning, calls, results or usage across snapshot/live overlap.
- A reconnect starts one new check, and a server that does not come back ends the run.

Mutation-tool scores are advisory. A tool that compiles mutants without the analyzer wall reports
kills that the real build would reject, so its results are replayed through the full build before
anyone relies on them.
