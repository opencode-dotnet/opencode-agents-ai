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
analyzers, formatting, Slopwatch, duplicated code and package validation. The repository has
dependency review, contribution files and three-OS CI. Changes land on `master` through the merge
queue, which requires `CI result` (`engineering/workflow.md`).

## Next

**The first preview package, `0.1.0-preview.1`.** It comes out when all of these are on `master`; its
publication is authorized separately.

1. The hooks before a tool, after it and for a permission, with the bridge that carries them.
2. The latest stable OpenCode .NET SDK.
3. The application's own model endpoint and key, with a sample, and `OnSessionModelRequest` for a token that
   changes.
4. Skills and agents from C#.
5. `ResponseFormat` and `RunAsync<T>`.
6. The release workflow:
   - the package README's links point to the packed commit;
   - a consumer whose target framework gets the netstandard2.0 asset on an unsupported runtime is warned;
   - tests cover both of these;
   - a changed bridge plugin without a new version stops the release
     ([issue 33](https://github.com/opencode-dotnet/opencode-agents-ai/issues/33)).

**The second preview package, `0.1.0-preview.2`:**

1. The five hooks of a session: `OnSessionPrompt`, `OnSessionRetry`, `OnSessionIdle`, `OnSessionStep` and
   `OnSessionContext`.
2. MCP servers for one session instead of the whole directory.

With it, every row of [feature parity](architecture/feature-parity.md) is proven, the list of the features of
Microsoft's GitHub Copilot provider. No stable version comes before that.

## Later

- One small example: two OpenCode agents and a .NET step in a MAF workflow, short enough to read in five
  minutes.

The layer above MAF is out of this repository's scope.
