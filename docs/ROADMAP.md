# Roadmap

Date: 2026-12-26

Operational state: what exists today, what is queued next, what is still open, and what is known to
be incomplete. This file is a summary and shrinks as work lands. `../AGENTS.md` routes to the
current architecture and engineering canon; decision records live in `adr/`. Work items are tracked
as GitHub Issues in this repository, on the family's
[project board](https://github.com/orgs/opencode-dotnet/projects/1). No date is promised for any item.

## Status

**`0.1.0-preview.1`, the first package, is on [NuGet.org](https://www.nuget.org/packages/OpenCodeDotNet.Agents.AI).**

`OpenCodeAgent` supports regular and streaming runs, answers as an object of a type, session reuse, permission callbacks, hooks before
and after a tool, for a permission, a prompt, each step and each request to a model, the application's own model endpoint,
skills, agents and MCP servers for one session, reconnect recovery and activity tags. The [README](../README.md) and its guides cover usage and limits.

The [quality gates](engineering/quality-gates.md) cover the public API of every shipped asset,
analyzers, formatting, Slopwatch, duplicated code, the memory that a run allocates, and package validation. The repository has
dependency review, contribution files and three-OS CI. Changes land on `master` through the merge
queue, which requires `CI result` (`engineering/workflow.md`).

## Next

Three steps lead from this preview to `1.0.0`. None of them has a date.

1. **Agents that work together.** An OpenCode agent hands its work over to another agent. A long task answers later, also after a restart of
   the application. In a group chat, each agent knows who said what.
2. **AWS.** Host the agent with AWS's own package for agents, and use an agent on Amazon Bedrock beside it.
3. **`1.0.0`.** The public names stay as they are from then on. Before that, the preview is used in real applications, and the names get a last look.

Every row of the first list in [feature parity](architecture/feature-parity.md) is proven or dropped with its reason; that list is the
features of Microsoft's Copilot provider. It is a preview: a later version can change its API.

The layer above MAF is out of this repository's scope.
