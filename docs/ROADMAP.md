# Roadmap

Date: 2026-12-22

Operational state: what exists today, what is queued next, what is still open, and what is known to
be incomplete. This file is a summary and shrinks as work lands. `../AGENTS.md` routes to the
current architecture and engineering canon; decision records live in `adr/`. Work items are tracked
as GitHub Issues in this repository; there is no project board. No date is promised for any item.

## Status

**Bootstrap complete. Nothing is installable yet, and no package is published.**

The canon, build backbone and CI workflows exist: the empty library, public API baseline on every
shipped asset, analyzer wall, format gates, Slopwatch, package validation, three-OS CI with its
`CI result` check, dependency review and contribution files. Everything lands on `master` through
the merge queue, which requires `CI result`. No provider behavior exists yet; the first version is
next.

## Bootstrap, in order

1. **Canon** - done.
2. **Target frameworks** - done (decided from the published assets of the dependencies).
3. **Build backbone** - done: the library project and the test project with the public API baseline,
   the analyzer wall, the format gates, Slopwatch and package validation.
4. **CI** - done: the CI workflow with its `CI result` check, dependency review, contribution files,
   and the merge queue and branch protection on `master` (`engineering/workflow.md`).
5. **First version** - `OpenCodeAgent` with the features of Microsoft's GitHub Copilot provider.
   [Feature parity](architecture/feature-parity.md) lists each one and its proof.
6. **One small example** - two OpenCode agents and a .NET step in a MAF workflow, short enough to
   read in five minutes.

## Later

- **First preview package** - publication is separately authorized.
  - Pin the package README's links to the packed commit, with absolute repository links in
    `README.md`.
  - Warn a consumer whose target framework resolves to the netstandard2.0 asset on an unsupported
    runtime.
  - Add the packaging tests for both mechanisms.
- The layer above MAF is out of this repository's scope.

## Known Gaps

- **No provider behavior yet.** The library's public surface is empty; the build backbone and local
  check in `engineering/quality-gates.md` are in place.
- **No clone gate yet.** It is deferred to the first version, no later than its first pull
  request that adds hand-written production or test code.
