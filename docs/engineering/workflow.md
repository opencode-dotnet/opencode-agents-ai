# Repository Workflow

Date: 2026-12-26

Canonical working agreements for research, implementation, temporary work, verification, and Git
history.

## Collaboration

- Be direct, practical, and clear. Challenge decisions with mechanisms and sources rather than
  convention; do not agree your way into a weaker architecture.
- A question asks for an answer, not an unrequested mutation. When a request is ambiguous, present
  the options, recommend one, and ask.
- Read the canon and the code a change touches before writing. When the request leaves the structure
  open, take the shape the surrounding code already uses and name it in your summary. Prefer the
  smallest correct change over a broad refactor.
- When implementation contradicts current canon, stop the affected work and follow
  `deviation-protocol.md`; never silently code around the contradiction.

## Claims about OpenCode

This rule covers every new claim that OpenCode cannot do something, in any words and in any text: a
design, a plan, an issue, a pull request, a review, a message. It does not cover the limits of .NET, of a
target framework or of this package.

What one part of OpenCode does not offer, another part often does. Check all of these places:

1. the HTTP API, with its WebSockets and experimental routes;
2. the configuration: files at every level, environment variables and feature flags;
3. the plugin API: hooks, transforms, Plugin RPC, events and everything else in the plugin's context;
4. MCP servers, including one that the client itself hosts;
5. OpenCode's own clients and built-in plugins: how they meet the same need;
6. a real OpenCode server: try it. If the other places gave nothing to try, say so.

Read OpenCode's source at the release that the referenced OpenCode .NET SDK is built against.
`spec/SNAPSHOT.md` in the `opencode-sdk-dotnet` repository names it.

Where the claim is first made, write the result of each place. Later text links to that record instead of
repeating it. Until every place is checked, write only where you looked, for example "not found in the
HTTP API", and rest no decision on it.

## Repository artifacts and temporary work

All repository-authored artifacts are written in English.

Everything temporary - prototypes, scratch scripts, probes, and working notes - lives under the
fully gitignored root `.scratchpad/` directory. Nothing permanent references it. Keep its minimal
`Directory.Build.props` stub as an empty project that disables central package management, so
scratch projects do not inherit the repository's strict build infrastructure. Validated outcomes
move into code or canonical documentation.

## Verification

Verification requirements live in `quality-gates.md`, including the local check a change needs before
its pull request and the full gate CI runs on it. Run the local check, confirm the CI result before
claiming completion, and state honestly what was not run.

## Findings

A finding that the change at hand does not fix gets a record before the work moves on. A product,
test, or documentation finding becomes an issue in this repository. A finding about process alone
is recorded outside this repository. A declined finding gets one line with its reason in the pull
request, and only when a later reader would find the same thing again. After a reading without a pull
request, that line goes into the brief of the next reader. Scratch notes, session messages, and review
reports are evidence, not records.

## Dependency refresh

Package versions live in `Directory.Packages.props`, the .NET SDK in `global.json`, and repository
tooling in `dotnet-tools.json`.
A refresh takes the latest stable versions; a prerelease arrives only with the work that needs it.
It lands as one pull request with one commit per class, in this order, so a class can be reverted
alone, and the pull request passes the full gate:

1. **.NET SDK band and servicing** - the newest servicing patch of the selected feature band in
   `global.json`, with `Microsoft.CodeAnalysis.NetAnalyzers` and `Microsoft.SourceLink.GitHub`,
   which follow that patch, and Polyfill. Polyfill's new members are audited against
   `BannedSymbols.txt`. A move to another feature band is an explicit change under
   `../architecture/platform-and-packaging.md`, not a refresh.
2. **Product dependencies** - MAF and the OpenCode .NET SDK, once they are taken. The CHANGELOG
   names every raised product dependency and the security fixes it carries. While this package is in
   preview, every new stable OpenCode .NET SDK release is taken. The downlevel bridge packages
   (`../architecture/platform-and-packaging.md`, Dependencies) move in the same commit as the SDK or
   MAF version that raises them, or earlier in an advisory pin bump. When MAF moves,
   `../architecture/feature-parity.md` is updated first.
3. **Analyzers** - the analyzer packages and Slopwatch. Every new diagnostic or Slopwatch finding
   is decided per rule under the analyzer policy in `quality-gates.md`, never by a blanket
   suppression. The NetAnalyzers diagnostics that class 1 brings are decided the
   same way.
4. **Test stack** - last, so a test-host regression is the last commit: TUnit with the
   Microsoft.Testing.Platform hang-dump extension on the platform line TUnit brings, the public API
   baseline's snapshot stack, and Testably and NSubstitute with its analyzer once a test takes them.
   A snapshot format change is reviewed as a complete diff. The playground's packages move here too,
   and with TUnit the version in `playground/workflow/shop/Directory.Packages.props`, because the
   shop is built outside this repository. Verify's open-source maintenance-fee exemption in
   `tests/Directory.Build.props` runs at most 12 months, and every refresh moves its end month.

A NuGetAudit advisory fails restore; its remedy is a prompt pin bump through this procedure, never a
suppression or an audit override (`quality-gates.md`).

### A release

`release.yml` publishes the package. It is started by hand on `master` with the version, and it publishes the commit on
which it runs. The maintainer's word for exactly this version and commit comes first, because GitHub asks nobody again.
The login needs no stored key: NuGet.org has a Trusted Publishing policy for this repository and the file `release.yml`,
without an environment, and the repository variable `NUGET_TRUSTED_PUBLISHING_USER` names its owner there. A new name for
the file needs a new policy first.

1. The commit that is released has the version in `Directory.Build.props`, a section of the CHANGELOG with its date, and
   a README that says how to install the package. Its CI on `master` is green.
2. On that commit, by hand: the server tests on Windows with every target framework (`quality-gates.md`), and one program
   as a single file and one with native AOT that use the packed file. A real model does one small run with a function and
   a hook.
3. A run without `publish`. It packs, checks and installs the package, and stops before the push.
4. The run with `publish` and the release notes. NuGet.org keeps a version for ever, so everything that can be refused is
   refused before the push. When a later job fails, run only the failed jobs again.
5. After the first release, `PackageValidationBaselineVersion` names the last published version.

When a job of the publishing run fails, nobody starts a new run. The GitHub release and the installation begin only after the
upload, so the failed job says what is public:

- **The login or the upload:** as a rule nothing is. Repair the policy or the variable, then run the failed jobs again. When the answer of
  an upload was lost, the second attempt takes its own package as done.
- **The GitHub release:** the package is public and stays. Run the failed jobs again. When that does not help, create the
  release by hand with the same tag, commit and notes. A GitHub release without a package cannot happen: it waits for the upload.
- **Installing from NuGet.org:** NuGet.org can need longer than half an hour. Look whether it lists the version, then run the failed jobs again.
- **The published package does not work:** its version can never be used again. The maintainer unlists it on NuGet.org, the GitHub
  release says so, and the next version repairs it.

The bridge plugin has a version of its own. CI compares the plugin with the one in the last published package and refuses
a change without a new version, because a copy that an application has installed in a project stays as it is.

### When the OpenCode .NET SDK moves

A new SDK version brings two sets of changes: the SDK's own, and those of the OpenCode release it is
built against. This package copies behaviour from OpenCode, so a green build does not show that the
copy is still right. The pull request that raises the SDK does all of this:

1. **The SDK.** Read its CHANGELOG from the old version to the new one. Adapt to changed API and
   behaviour, and replace a workaround here that the new version makes unnecessary.
2. **OpenCode.** `spec/SNAPSHOT.md` in the SDK repository names the OpenCode release at each SDK tag.
   Between the old and the new release, read the diff of every file that `spec/source-watch.json`
   lists for `opencode-agents-ai`, and close the issues that the SDK's refreshes opened here for
   those files.
3. **Decide each copied behaviour.** It is confirmed, adapted in the same pull request, or a
   divergence that the maintainer approved, recorded with its reason. "Not checked" is not a result.
4. **Try it.** Raise `tools/opencode/package.json` and its `bun.lock` to that release, and run the server
   tests (`quality-gates.md`).
5. **The oldest OpenCode.** Raise `Oldest` in `Turns/ServerVersion.cs`, and with it the README and `agent-integration.md`, when this package now needs something that this version does not have.
6. **Record it.** `../architecture/agent-integration.md` names the OpenCode release its copied
   behaviours were last checked against. That release is always the one of the referenced SDK.

A behaviour newly copied from OpenCode gets an entry in the SDK's source watch, so that its next
change is seen.

## Documentation sessions

Research and decision sessions end with a documentation pass. Current canon or ADR updates when a
decision changes, and operational state in the roadmap, land here as one coherent commit when
the maintainer asks for it. The chronological research log (question -> finding -> decision) and
topic evidence are kept outside this repository, and canon cites them by date and title
(`documentation.md`).

Documentation maintenance follows `documentation.md`, especially its lossless-relocation and
single-owner rules.

## Commits and CI

Whether the CI workflow, the merge queue, and the protection of `master` are in place yet is
operational state in `../ROADMAP.md`; the rules below are the contract they implement.

- Commit only when the maintainer asks for it or inside the agreed development loop where
  committing is part of the flow. A request to commit is that approval: commit without asking again.
- The development loop: commits and pushes on feature branches need no per-commit approval. A
  merge to `master` needs the maintainer's approval, and so does a package-candidate commit;
  approving a candidate commit authorizes no publication.
- Use Conventional Commits: `feat`, `fix`, `perf`, `docs`, `test`, `refactor`, `build`, `ci`, or
  `chore`. Commits and pull request descriptions carry no AI-attribution trailers or footers
  (session links, co-author lines, "generated with" notes), even when a tool adds them by default.
- `perf` is distinct from `refactor` because performance work requires before/after measurement
  evidence.
- A pull request opens once its change is reviewed and, where `quality-gates.md` asks for the
  local check, has passed it, so the CI the pull request triggers runs on finished work.
- Everything lands on `master` through the merge queue, release changes included. `master`
  requires the queue and the `CI result` check, for administrators too.
- A pull request joins the queue on the maintainer's approval, once the `CI result` check of its
  own head is green. The queue tests it again on top of current `master` and the entries ahead of
  it, and merges only on that green: a green result from an older base is not enough. After the
  merge, the work is done when the CI the merge commit triggers on `master` is green; a merge of
  only Markdown or `LICENSE` triggers none, and its queue result stands.
- CI runs on every pull request and queue entry. A change that touches only Markdown or `LICENSE`
  passes without the build and test jobs. Never put `[skip ci]` in a pull request's commits: the
  required check would not report, and the pull request could not join the queue.
