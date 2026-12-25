# Engineering Quality Gates

Date: 2026-11-16

Canonical quality policy for product code, repository tooling, tests, analyzers, dependencies,
performance evidence, and completion claims.

## Assurance posture

The repository is defensive and fail-closed by default. Guard public preconditions and local
representability, assert internal invariants, and fail loudly rather than guess. Do not turn that
posture into a second validator for what MAF and the OpenCode .NET SDK already validate at their
boundaries; product rules guard what the product decides.

Assurance intensity follows blast radius:

1. The shipped provider library receives the strongest evidence at its MAF and OpenCode boundaries.
2. Delivery artifacts are protected by inspecting the packages the .NET SDK actually produced,
   never by matching version labels alone.
3. Repository tooling receives targeted evidence for its actual consumers and
   known lossy seams. Every additional mechanism must name a consumer or a concrete failure it
   prevents.

The testing posture is deliberately strict: observation-based gates, deterministic tests, fakes
only for published contracts, TUnit on Microsoft.Testing.Platform, real-process integration where
the process boundary is the product, and three-OS managed acceptance. A flaky test is fixed at its
root cause. It is never retried, given a wider bound, or quarantined.

Claims stay separate. Package compatibility and provider behavior against an OpenCode server
process are distinct claims, and the evidence for one never stands in for another. No artifact or
platform is claimed as supported before its own gate has run on it.

## Analyzer policy

The analyzer wall is fail-closed and final. Build owns compiler, SDK CA, third-party analyzer,
source-generator, and build-enforceable IDE diagnostics; the warning-level style formatter owns
Roslyn rules classified `EnforceOnBuild.Never` plus deterministic import organization. Do not
relitigate or broadly weaken either side to make a change pass. Redundant rules are deliberate where
their coverage differs or supplies defense in depth. When a rule misfires on valid code, use a
narrowly scoped per-rule arbitration comment that names the winning rule or contract; never roll
back the policy globally. An arbitration is a suppression channel: it follows the suppression
policy in `slop-review.md`, so a new one needs the maintainer's approval.

- A rule that cannot fire here but still costs build time is switched off compilation-wide in the
  repository-root `.globalconfig`, with the same winner-naming reason and a removal trigger. A
  file-scoped `.editorconfig` severity hides the diagnostic, but the analyzer still runs: Roslyn
  skips an analyzer only when all its diagnostics are off for the whole compilation. The repository
  has no `.globalconfig` until such a rule is proven on this build graph with the pinned analyzer;
  an entry is never borrowed from another repository.
- `LangVersion=15.0` and `AnalysisLevel=11.0` are deliberate numeric pins. Never replace either
  with `latest`. Future language changes move the numeric pin intentionally.
- C# 15 on net472 is unsupported by the platform documentation but deliberate repository practice,
  enabled by source polyfills.
- `GenerateDocumentationFile=true` is load-bearing because CLI builds do not report IDE0005
  consistently without it. Keep the adjacent guard comment in `Directory.Build.props`.
- Analyzer package currency is manual. Since SDK 9, the build does not warn reliably when the
  pinned NetAnalyzers package falls behind the .NET SDK; deliberate analyzer-package updates own
  that comparison explicitly.
- Repository-wide analyzer packages inherit into every project, and global warning escalation has
  no `WarningsNotAsErrors` escape. A project `NoWarn` row is a suppression; it would apply equally
  to build and format, so build mechanically owns enabled warning/error diagnostics from every
  third-party analyzer.
- Product code uses `ConfigureAwait(false)`, triple-enforced by CA2007, MA0004 in `Always` mode,
  and VSTHRD111. Tests are exempt from all three rules.
- `CA1502` attributes local functions declared in top-level statements to the compiler-generated
  `Main`, so a top-level `Program.cs` accumulates local-function complexity onto one
  method. Split the dispatch into a named class instead of arbitrating the rule.

## Dependency audit

Restore runs NuGet's default audit, and the warnings-as-errors wall turns an advisory into a
restore failure. There is no exception: no audit
suppression, no lowered audit level or mode, no `NoWarn` for an audit warning. The remedy for an
advisory is a prompt pin bump through the dependency refresh in `workflow.md`, never a suppression
or an audit override.

Build-time audit judges the advisories that exist when the build runs. The other half is the
`dependency-review` workflow on pull requests: it reads the pull request's dependency diff and fails
on a newly introduced package with an advisory of moderate severity or above, so a new package is
judged before it merges. It updates nothing. GitHub's dependency graph does not read
`Directory.Packages.props`, so the review sees a new package's name but not its centrally managed
version (it reports `>= 0`); the version-level advisory gate is the restore audit above.

## Completion gate

"Builds" and "works" are different claims. A pull request is ready for the merge queue when the CI
its own head triggers is green: the lint job, the three operating-system legs and the server tests run every step of
the full gate below. A green queue run permits the merge; the change is complete when the CI its
merge commit triggers on `master` is green. Which changes skip those jobs, and what a merge
requires, are in `workflow.md`.

Before a pull request opens, run the local check from the repository root. It catches failures
before they cost a CI run. A current handoff may add scope-specific checks but cannot weaken it.
The local check builds with the analyzer wall on and runs every test module of the solution:

```powershell
dotnet tool restore
dotnet tool run slopwatch analyze --exclude ".scratchpad/**" --fail-on warning
dotnet build OpenCode.Agents.AI.slnx --configuration Release
dotnet format whitespace OpenCode.Agents.AI.slnx --verify-no-changes --no-restore
dotnet format style OpenCode.Agents.AI.slnx --verify-no-changes --no-restore --severity warn
bun tools/jscpd/node_modules/jscpd/run-jscpd.js
dotnet test --solution OpenCode.Agents.AI.slnx --configuration Release --no-build --report-trx --results-directory artifacts/test-results --minimum-expected-tests 1
```

Every compiler, analyzer, style and test step must succeed, and every test module must execute
tests; a module that runs none fails the gate. MSBuild task warnings are errors too
(`MSBuildTreatWarningsAsErrors` in the root props), so SourceLink's report of missing repository
metadata fails the build: that is a failing gate to report, never one to suppress.

Test options are written directly on the command, not after a `--` forwarding separator, so their
scope is unambiguous. A tree-node filter takes OR only inside one path segment:
`"/*/*/(ClassA|ClassB)/*"`, never `"/*/*/ClassA/*|/*/*/ClassB/*"`. A category-filtered solution run
can return the zero-test exit code 8 for a module with no matching tests, so a category run targets
the owning project with `--project` instead.

Slopwatch runs from the root tool manifest against the repository's own baseline in
`.slopwatch/baseline.json`, which holds no entries; `analyze` refuses to run without a baseline. It
excludes local scratch work because that is not repository-authored product surface. A failed,
skipped, weakened, or unrun gate must be reported honestly.

The full gate is what CI runs. It runs locally only when a handoff asks for it or a CI failure
needs reproducing. Any local test run, check or gate, runs on an otherwise idle machine: the
real-process tests have hang guards, and a concurrent build, package install or second gate on the
same machine can turn them red without any change to the code. A red result is recorded before any
rerun.

A change limited to Markdown and `LICENSE` needs no local check.

A fresh clone or worktree needs Bun and runs `dotnet tool restore` once before its first local
check, which makes the repository's local tools, Slopwatch among them, available. It also runs
`bun install --cwd tools/jscpd --frozen-lockfile --ignore-scripts` to install the pinned clone
detector.

The build is the semantic analyzer wall: compiler diagnostics, build-enforceable IDE rules, SDK CA
rules, third-party analyzers, and source-generator diagnostics run there for every compilation. The
local check builds with the wall on. CI runs it once, in the lint job's Linux build, which sets
`IncludeNet472Tests` so the Windows-only net472 test targets are analyzed too; the three OS legs
build with `RunAnalyzers=false`. Every OS compiles the same LF-normalized sources for the same
targets, apart from those net472 test targets, which are the only OS-conditioned setting that
reaches a compilation, so a second analysis per OS would find nothing new and only cost build time.
The whitespace pass separately retains UTF-8, LF, final-newline, trailing-whitespace, and
syntax-whitespace enforcement. The warning-level style pass retains deterministic import
organization and every configured Roslyn style error, including rules classified
`EnforceOnBuild.Never`, without rerunning the SDK CA and third-party analyzer set. It deliberately
uses no diagnostic allow-list so future warning/error style rules remain covered automatically.

## Server tests

The bridge runs inside OpenCode, so only a real server shows that a hook holds. `tests/OpenCode.Agents.AI.ServerTests`
starts its own servers with a scripted model: it needs an OpenCode executable of the release that the
SDK is built against, and no key. The solution builds it, and `dotnet test` on the solution does not run
it. CI runs it on Linux with .NET 10. A change of `opencode-plugin/` or of `Bridge/`, a new version of the SDK, and a release
each need this run on Windows too, with every target framework:

```powershell
$env:OPENCODE_CLI = '<path of the OpenCode executable>'
dotnet run --project tests/OpenCode.Agents.AI.ServerTests --configuration Release --framework net10.0
```

## Allocated bytes

`AllocationTests` counts what one turn allocates, with the SDK and Microsoft's library: a question, a question with a C# function, and
a long answer, on each runtime. It plays a recorded server from memory, so it needs no OpenCode, and it runs with the unit tests in
each leg. More than `Allocations/allocation-baseline.txt` allows fails, and clearly less fails too, so that a gain is recorded. The
failure names the measured bytes. Record a new number only for a cause that you can name in the pull request.

## Continuous integration

This is the decided CI contract; `../ROADMAP.md` records whether it is in place.

- **Triggers.** Pull requests and merge-queue entries (`merge_group`) always start the workflow,
  with no path filter, so the required check reports on every change. Pushes to the default branch
  ignore Markdown and `LICENSE`. A commit never carries `[skip ci]`.
- **Changes job.** A `changes` job classifies the diff. A change limited to Markdown and `LICENSE`
  skips the lint, build/test, server tests and package jobs inside the run instead of skipping the run, which would leave
  the required check missing. Pull requests compare their synthetic merge ref with its first
  parent; merge groups compare with their declared base, including preceding queue entries.
  Git supplies NUL-separated paths with rename detection disabled, so a source-to-Markdown rename
  still selects code. Only an ordinal `.md` suffix or the exact root `LICENSE` path is exempt.
- **Lint job.** One Linux job restores the local tools, runs Slopwatch, the Release build with the
  analyzer wall, both format passes, and the clone gate.
  `IncludeNet472Tests` adds the net472 test targets to this build.
- **Build/test legs.** Windows, Linux and macOS legs (`windows-2025`, `ubuntu-24.04`, `macos-15`)
  build in Release with `-p:RunAnalyzers=false` and run every test project under the session timeout
  and hang dump below, with `fail-fast: false`. Each sets `TUNIT_DISABLE_ARTIFACT_UPLOAD: true` on
  every test step so TUnit does not upload with the ambient runtime token. net472 tests run on the
  Windows leg.
- **Server tests job.** One Linux job runs the server tests above on .NET 10. It installs OpenCode's published
  executable from `tools/opencode/`, whose `bun.lock` has the checksum. A test that fails only on the hosted
  machine is a finding with a cause; it gets no second try.
- **Package job.** `package.yml` packs the library once with validation, checks the packed files, and installs
  exactly that file in the applications of `tests/package-consumers/`: on Linux with .NET 10 and 11, on Windows with .NET
  Framework 4.7.2, and through a library that is a package itself. Each one does a run with a hook against a real
  OpenCode, so it fails when the plugin does not arrive. One more project targets a .NET that is not supported and must
  get the warning. These projects take nothing from this repository but the packed file. The release calls the same
  workflow.
- **`CI result`.** One fail-closed job named `CI result` runs with `if: always()`, needs every
  other job, and is the one required check: a skipped matrix leg reports under its unexpanded name,
  so the legs cannot be required one by one. A change that reaches code needs every job green; a
  documentation-only change needs the changes job green and the skipped jobs skipped.
- **Merge queue.** Everything lands on the default branch through the merge queue, which requires
  the `CI result` check (`workflow.md`).
- **Least privilege and bounds.** The workflow has `contents: read`; the build/test job alone also has
  `checks: write`, which the test reporter needs to publish its check run; a superseded pull request
  run is cancelled, while each default-branch push has a per-commit concurrency group so a newer commit
  does not cancel its pending or running workflow; every job has a bounded timeout. The .NET SDK is set
  up from `global.json` and each job logs the version that resolved. The jobs that run tests also install the
  .NET 10 runtime, which that SDK does not bring. Steps run in `pwsh` and check
  every command's exit code. Job bounds are 5 minutes for classification, 30 for lint, 55 for each
  build/test leg, 20 for the server tests, 20 for the pack and for each consumer, and 5 for the aggregate check.
- **Artifacts.** Each build/test leg uploads `artifacts/test-results/**` with `if: always()`, an
  OS-specific artifact name and seven-day retention. This directory holds the test platform's TRX
  files, TUnit HTML and JSON reports and, on a hang, hang-dump files; all are uploaded. No redaction
  or size-processing step is needed: the upload step uses no secret, every test step sets
  `TUNIT_DISABLE_ARTIFACT_UPLOAD` to prevent automatic upload without disabling report generation,
  and the jobs run on ephemeral hosted runners. Test listings stay in the job log.
  Upload failures remain blocking and never turn a failed test green. The only `continue-on-error`
  steps are the test reporter for fork pull requests, which lack the permission, and the BadgeSmith
  steps. The BadgeSmith steps run on master pushes only, for each operating system and for the server tests; the update step reads
  `secrets.TESTDATASECRET` and posts the test counts. A failed badge post never fails CI.
- **Actions.** Most actions are referenced by major version tag (`actions/checkout@v7`,
  `actions/setup-dotnet@v6`, `actions/upload-artifact@v7`, `actions/download-artifact@v8`,
  `oven-sh/setup-bun@v2`); a major tag
  is not an immutable SHA pin. Three actions are pinned by commit SHA, as in the OpenCode .NET SDK: `dorny/test-reporter` (v3.0.0),
  `NuGet/login` (v1.2.0), which gets the right to publish,
  and the BadgeSmith action, checked out from `localstack-dotnet/badge-smith` at the commit its live
  API runs.
- **Dependency review.** The `dependency-review` workflow (Dependency audit, above) runs on every
  pull request with `contents: read`, using `actions/dependency-review-action@v5` without PR comments.
  `CI result` does not cover Dependency Review; the maintainer checks it before queue entry.

The matrix's exact test command is:

```powershell
dotnet test --solution OpenCode.Agents.AI.slnx --configuration Release --no-build --report-trx --results-directory artifacts/test-results --minimum-expected-tests 1 --timeout 25m --hangdump --hangdump-timeout 15m --hangdump-type Mini
```

After a failed test step, if the build succeeded and the run was not cancelled, a bounded diagnostic
step runs `dotnet test --solution OpenCode.Agents.AI.slnx --configuration Release --no-build --list-tests`.
This lists tests without executing them again. Both steps disable TUnit artifact upload.

`CI result` accepts exactly these dependency states; missing, failed, cancelled or invalid states
fail closed:

| Changes result | Code output | Lint result | Build/test result | Server tests result | Package result | Verdict |
|---|---|---|---|---|---|---|
| `success` | `true` | `success` | `success` | `success` | `success` | Pass |
| `success` | `false` | `skipped` | `skipped` | `skipped` | `skipped` | Pass |
| Any other combination | | | | | | Fail |

No YAML parser or actionlint tool is provisioned here. Review workflow syntax before submission;
the first pull request's hosted run is the parse check, not evidence supplied by a local build.

A prerequisite that is missing or coverage that is unavailable is a visible blocker, never a silent
skip and never a green support claim.

### Session timeout and hang dump

Every CI test step runs under a 25-minute session timeout and a hang dump:
`--timeout 25m --hangdump --hangdump-timeout 15m --hangdump-type Mini`. The session timeout makes a
hung module fail inside its step instead of at the job timeout. That timeout runs inside the test
host, and a hang that stops the host's own timer stops it too. So each test step also carries
`timeout-minutes: 35`, which the runner enforces from outside the host: a hung step fails within 35
minutes, before the merge queue's check timeout drops the pull request.

A test host with no activity for 15 minutes is taken as hung. Microsoft.Testing.Platform's hang-dump
extension, whose controller is a process of its own, then lists the tests still running, writes a
mini dump of the host into the step's results directory, which the job uploads, and ends the host.
Every test project references the extension: `--hangdump` exits with code 5 in a module without it.
An expired session exits with code 7 and keeps the TRX of the rows that finished, but it doesn't
name the rows still in flight. When a test step fails, the job also writes that step's test listing
to the job log, and the rows in flight are among those listed but not recorded.

## Clone gate

The lint job and the local check run the pinned jscpd in `tools/jscpd/` from the repository root. Its
configuration, `.jscpd.json`, covers the C# code in `src/` and `tests/` with clones of at least 50
tokens. A clone that `tools/jscpd/baseline.json` does not hold fails the check, and the output names its
two places.

The configuration ignores using directives and three lines that only guard an argument: the constructor
assignment `_name = name ?? throw new ArgumentNullException(nameof(name));`,
`ArgumentNullException.ThrowIfNull(name);` and `ArgumentException.ThrowIfNullOrWhiteSpace(name);`.
jscpd skips a pattern that it cannot compile without failing, so a change to a pattern is tried once
with a clone that it must hide.

`--update-baseline` rewrites the baseline. A pull request that adds an entry says in its body why the
clone stays.

## Package compatibility

The package job packs the library with validation on for every code pull request, and the release
publishes the file of the same job. Package validation runs even without a published-release
baseline. From the first published release, packs also compare against the previous published
release, named by `PackageValidationBaselineVersion` in `Directory.Build.props`; before that there
is no published-release baseline. The local check does not pack with validation, so package
validation never needs nuget.org locally; the package job's pack is this check.

## Owned processes

A gate that starts a process owns it. Every process a test, fixture or script starts is ended and
awaited with `Process.WaitForExitAsync`, its readers are joined, and its owned roots are removed
afterwards. The `Process` instance is retained until disposal; the owner ends only processes it
started. A missing prerequisite fails fast and names the missing requirement.
`testing-style.md` §6 owns the authoring rules.

## Performance

Performance is a standing concern weighted by artifact. The provider's request paths avoid
needless allocation and redundant parsing, copying, buffering, and enumeration. Do not speculate:
a performance claim carries exact before/after evidence measured in one environment, and a
performance change is not disguised as a refactor (`workflow.md`). A benchmark project arrives only
with a performance claim that needs one.
