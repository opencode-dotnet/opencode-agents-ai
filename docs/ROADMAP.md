# Roadmap

Date: 2026-12-22

Operational state: what exists today, what is queued next, what is still open, and what is known to
be incomplete. This file is a summary and shrinks as work lands. `../AGENTS.md` routes to the
current architecture and engineering canon; decision records live in `adr/`. Work items are tracked
as GitHub Issues in this repository; there is no project board. No date is promised for any item.

## Status

**The provider is available from source. No package is published yet.**

`OpenCodeAgent` supports regular and streaming runs, session reuse, permission callbacks,
reconnect recovery and activity tags. The [README](../README.md) covers usage and limits.

The [quality gates](engineering/quality-gates.md) cover the public API of every shipped asset,
analyzers, formatting, Slopwatch, three clone baselines and package validation. The repository
has dependency review, contribution files and three-OS CI. Changes land on `master` through
the merge queue, which requires `CI result` (`engineering/workflow.md`).

## Next

1. **First version** - `OpenCodeAgent` with the features of Microsoft's GitHub Copilot provider.
   [Feature parity](architecture/feature-parity.md) lists each one and its proof.
2. **One small example** - two OpenCode agents and a .NET step in a MAF workflow, short enough to
   read in five minutes.

## Later

- **First preview package** - publication is separately authorized.
  - Pin the package README's links to the packed commit, with absolute repository links in
    `README.md`.
  - Warn a consumer whose target framework resolves to the netstandard2.0 asset on an unsupported
    runtime.
  - Add the packaging tests for both mechanisms.
- The layer above MAF is out of this repository's scope.
