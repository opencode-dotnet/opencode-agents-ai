# Roadmap

Date: 2026-12-25

Operational state: what exists today, what is queued next, what is still open, and what is known to
be incomplete. This file is a summary and shrinks as work lands. `../AGENTS.md` routes to the
current architecture and engineering canon; decision records live in `adr/`. Work items are tracked
as GitHub Issues in this repository, on the family's
[project board](https://github.com/orgs/opencode-dotnet/projects/1). No date is promised for any item.

## Status

**The provider is available from source. No package is published yet.**

`OpenCodeAgent` supports regular and streaming runs, answers as an object of a type, session reuse, permission callbacks, hooks before
and after a tool, for a permission and before each request to a model, the application's own model endpoint,
skills and agents, reconnect recovery and activity tags. The [README](../README.md) covers usage and limits.

The [quality gates](engineering/quality-gates.md) cover the public API of every shipped asset,
analyzers, formatting, Slopwatch, duplicated code, the memory that a run allocates, and package validation. The repository has
dependency review, contribution files and three-OS CI. Changes land on `master` through the merge
queue, which requires `CI result` (`engineering/workflow.md`).

## Next

**The first preview package, `0.1.0-preview.1`.** The release workflow and its policy on NuGet.org are there.
The steps are in `engineering/workflow.md` ("A release"); the publication is authorized
separately.

**The second preview package, `0.1.0-preview.2`,** is built, on branches of its own. It brings:

1. A run that ends by itself when its turn, a subagent or a shell has died with the server.
2. The five hooks of a session: `OnSessionPrompt`, `OnSessionRetry`, `OnSessionIdle`, `OnSessionStep` and
   `OnSessionContext`.
3. MCP servers for one session instead of the whole directory.
4. A check of OpenCode's version when a run starts, so that one that is too old is named.

With it, every row of [feature parity](architecture/feature-parity.md) is proven, the list of the features of
Microsoft's Copilot provider. No stable version comes before that.

## Later

- One small example: two OpenCode agents and a .NET step in a MAF workflow, short enough to read in five
  minutes.

The layer above MAF is out of this repository's scope.
