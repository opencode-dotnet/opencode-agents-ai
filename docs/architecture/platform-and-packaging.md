# Platform and Packaging Architecture

Date: 2026-12-26

Canonical current rules for product identity, projects, the build toolchain, dependencies,
versioning, NuGet packaging, and licensing. The agent boundary lives in `agent-integration.md`.
This document states the decided contract; which parts are implemented is operational state in
`../ROADMAP.md`.

## Identity

| Identity | Value |
|---|---|
| Repository | `opencode-dotnet/opencode-agents-ai` |
| Product project, assembly, and root namespace | `OpenCode.Agents.AI` |
| NuGet package | `OpenCodeDotNet.Agents.AI` |

The NuGet ID and the CLR names are deliberately distinct: nuget.org reserves the `OpenCode.`
prefix for an unrelated owner.

## Projects

| Project | Role |
|---|---|
| `src/OpenCode.Agents.AI` | The MAF provider library; the only distributed product |
| `tests/OpenCode.Agents.AI.Tests` | Product tests, including the public API baseline |
| `tests/OpenCode.Agents.AI.ServerTests` | Tests of the hooks and their bridge against a real OpenCode server |

The test projects are not package artifacts.

A project under `playground/` is a consumer example. It references the library by project
reference, follows the library's quality rules, is never packed, and nothing under `src/` depends
on it. Its packages, such as Aspire, reach no consumer of the library.

A folder, helper, or project is created only for a consumer: there is no shared test library,
benchmark project, or generator without one.
`Directory.Build.targets` and `.globalconfig` exist only for an actual late-bound invariant or a
validated compilation-wide arbitration (`../engineering/quality-gates.md`).

## .NET SDK

`global.json` selects the .NET SDK. A move to another feature band, or to a newer .NET major, is
an explicit change, not drift.

## Target frameworks

The package matrix follows Microsoft's support lifecycle: every modern .NET version Microsoft
supports, plus `net472` and `netstandard2.0`. It is:

```text
netstandard2.0;net472;net10.0;net11.0
```

A version joins at its first go-live release candidate and leaves no later than its end of
support; a non-preview package is built only on a GA SDK. `global.json` pins the GA .NET 11 SDK.
`Directory.Build.props` holds every target-framework literal: `DefaultTargetFramework` (the LTS
release), `LatestTargetFramework`, `AllTargetFrameworks` for the package, and
`TestTargetFrameworks` for the test project, which adds `net472` on Windows.

`net472` owns .NET Framework-specific compile and runtime behavior. `netstandard2.0` is the broad
compatibility bridge and has no runtime of its own; net472 legs proxy its downlevel behavior. It is
a compatibility asset, not a supported runtime: a consumer on another runtime can install it, but
support and testing cover the targeted runtimes only. The package's targets file gives such a consumer a
warning, which `SuppressTfmSupportBuildWarnings` silences; it names the oldest supported versions, so it
changes together with the matrix.

Every asset of a package exposes the same public API, held to that package's one reviewed baseline:
a test reads each shipped asset from the build output and compares it. The reviewed differences are
the trimming and native AOT annotations (`RequiresUnreferencedCode`, `RequiresDynamicCode`) and the
`Experimental` marks, which are public attributes on .NET only; the `netstandard2.0` and `net472`
assets carry internal copies, so their members render without them. Any other difference fails the
test.

Modern C# on downlevel targets is deliberate and supported inside this repository by the private,
source-only Polyfill package. Exact package versions belong to `Directory.Packages.props`, not this
document. A polyfilled member whose downlevel behaviour is a hazard is banned in
`BannedSymbols.txt`, which names its replacement when one exists.

When an API is missing on `net472` or `netstandard2.0`, the order is: code that all targets share,
then Polyfill, then an `#if`, then code of our own. A missing API starts the search and does not end
it. A gap that stays open is recorded in this section with what a user sees, what was tried and what
closing it would take. None is known today.

## Dependencies

- `Directory.Packages.props` is the one central package-management owner, with literal pinned
  versions; project references are versionless. Exact versions are read there, not from this
  document. A new package enters through `dotnet add package`.
- Only genuinely aligned release families share a version variable. There are no floating
  versions, no unused version variables, no transitive pinning, and no lock-file policy.
- Declare explicitly every package this repository's source uses directly; trust the transitive
  graph otherwise. A new shipped dependency is a maintainer decision recorded with its consumer; no
  package is added for a capability no scheduled work consumes.
- The provider consumes the OpenCode .NET SDK only as the published package `OpenCodeDotNet.Sdk`,
  never its source or internals; it is added with its first consumer.
- On `netstandard2.0` and `net472` the library declares directly the packages its source uses
  that the modern targets carry inbox: `System.Text.Json`, `Microsoft.Bcl.AsyncInterfaces`,
  `System.Threading.Channels` and `System.Diagnostics.DiagnosticSource`. The highest minimum
  declared by the OpenCode .NET SDK and MAF for those targets is the floor when they declare
  one.
  The advisory pin-bump path below and class 2 of
  the [dependency refresh](../engineering/workflow.md#dependency-refresh) govern updates.
- MAF packages are added with their first consumer. The dependency direction and the MAF boundary
  are owned by `agent-integration.md`. `Microsoft.Agents.AI` has `ChatClientAgentRunOptions`, in which the framework gives
  an agent the functions for a handover. An application with one of the framework's workflows has that package already. For
  one without, it is about 4 MB more on .NET 10, and other packages, among them a tokenizer and Protobuf.
- `Microsoft.Extensions.Logging.Abstractions` serves the `ILoggerFactory` of the constructors and of `AsAIAgent`, as in
  Microsoft's Copilot provider.
- Two npm packages serve the checks, each pinned exactly with its own `bun.lock`: the clone detector in
  `tools/jscpd/package.json`, and the OpenCode executables of the server tests and the package consumers in `tools/opencode/package.json`.
- Restore uses `nuget.config` with a cleared source list and nuget.org only, unless a concrete new
  source is approved. NuGetAudit fails restore on an advisory (`../engineering/quality-gates.md`),
  and the remedy is a prompt pin bump (`../engineering/workflow.md`).

## Versioning

Root `Directory.Build.props` is the single version owner (`VersionPrefix` and `VersionSuffix`).
The product and package versions are checked projections of it, not independent release
identities. This package versions on its own. A preview version authorizes no publication.

## Packages

- `OpenCode.Agents.AI` is the MAF provider library. Its published package id is
  `OpenCodeDotNet.Agents.AI`; the packable project states its own `PackageId`.
- Exact package references and dependency versions are read from project files and
  `Directory.Packages.props`. Documentation records policy, not a second version inventory.
- A future package is added only for a real distribution boundary; repository layout alone does
  not justify another artifact.
- The package carries the bridge, `opencode-plugin/index.ts`, and the targets that copy it beside an application, also
  for one that references the package through another project. OpenCode loads a folder, so the file is never part of
  a single file.
- NuGet.org shows the README outside the repository, so the pack turns its relative links into links to the packed
  commit on GitHub.
- The public surface is held to one reviewed public API baseline (`../engineering/testing-style.md`).
  Package validation and its published-release baseline follow `../engineering/quality-gates.md`.

## Licensing

The repository uses the MIT license in `LICENSE`; `THIRD-PARTY-NOTICES.md` carries the notices of
derived content. Repository packages ship the license through `PackageLicenseFile`. Project and
pack files own the mechanical packaging configuration.
