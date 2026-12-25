# Contributing to OpenCode Agents AI

Open an [issue](https://github.com/opencode-dotnet/opencode-agents-ai/issues) for a bug, question or idea.
Search existing issues and the [roadmap](../docs/ROADMAP.md) first. Agree on the approach before
starting work beyond a small fix; describe the use case before proposing an API.

## Develop from source

You need Git, PowerShell (`pwsh`), Bun and the .NET SDK selected by [`global.json`](../global.json).
[Quality gates](../docs/engineering/quality-gates.md) has the exact commands. Bootstrap tests require no
OpenCode server, model provider, submodule or container.

[Agent integration](../docs/architecture/agent-integration.md) describes the boundary between Agent Framework and
OpenCode, and [`GLOSSARY.md`](../GLOSSARY.md) defines the terms that this repository uses.

Start at [`AGENTS.md`](../AGENTS.md) for the canon relevant to your change. Prove a behavior
change, and keep affected documentation current in the same change. The
[testing style](../docs/engineering/testing-style.md) says when the proof stays as a test, and defines
test placement, real-process ownership and cleanup; the [coding style](../docs/engineering/coding-style.md) defines implementation shape.

## Submit a pull request

1. Work on a feature branch and keep the change focused on its issue.
2. Run the [local check](../docs/engineering/quality-gates.md#completion-gate) before opening the
   pull request, unless the change is limited to Markdown and `LICENSE`. The full gate runs in CI;
   run it locally only when requested or reproducing a CI failure.
3. Apply the [slop-review rubric](../docs/engineering/slop-review.md). Do not weaken tests, retry
   failures or hide warnings to get green checks. List any suppression changes explicitly.
4. Use [Conventional Commits](https://www.conventionalcommits.org/). Neither commits nor pull request
   bodies carry AI-attribution trailers, co-author lines or session links.
5. In the pull request, name each new test and the defect that only it catches, or write "none" and how
   the change was proven.
6. Address review feedback and report the checks you actually ran, with SDK, OS and test counts.
   Build, test and package evidence are separate claims: CI builds and tests on Windows, Linux and macOS, with net472 on
   Windows, and that does not prove a publication.

The [workflow policy](../docs/engineering/workflow.md#commits-and-ci) owns approval and delivery:
maintainer approval and a green pull request permit queue entry, a green queue run permits the
merge, and a green `master` run completes delivery (the queue result stands for Markdown/`LICENSE`
changes whose push run is ignored). The maintainer also checks Dependency Review before queue
entry. The roadmap records whether the workflow, queue and branch protection are active; workflow
code alone is not hosted evidence.

## Report a bug

Use the [new-issue page](https://github.com/opencode-dotnet/opencode-agents-ai/issues/new).
Include a minimal reproduction, expected and actual behavior, environment details, the package
version or source commit, the target framework, and the OpenCode server version. Redact secrets
and private content from configuration, errors and logs; never attach a profile, token or
certificate. Reporters do not need to run the contributor test suite.

## License

By submitting a contribution, you license it under the project's [MIT License](../LICENSE).
There is no separate CLA.
