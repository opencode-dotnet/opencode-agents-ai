# Vision

Date: 2026-12-22

**Microsoft Agent Framework, adapted to OpenCode: what Microsoft's GitHub Copilot provider does for
Copilot, this package does for OpenCode, with the same features and through the same abstractions.**

## Who it is for

.NET engineers who build their own agent applications with Microsoft Agent Framework (MAF) and want
OpenCode to do the coding work in them. They design the workflow, choose the models and grant the
permissions. OpenCode becomes one more `AIAgent` beside their other agents and their own code.

## What done means

Every row of [feature parity](architecture/feature-parity.md) is proven, or the maintainer has dropped
it because OpenCode cannot support it.

## What it is not

- Not a workflow engine, a review loop, a user interface or a hosting model. MAF and the application
  own those.
- Not a second harness. OpenCode keeps its own tools, context and sessions.
- Not defined by its examples. An example shows the package, stays small and never sets its scope.

## How it is used

- Every design, plan and brief starts with the bold sentence above, word for word, and names the
  parity rows it serves.
- Work that serves no row starts only when the maintainer decides so.
- What a design, plan or brief leaves out or leaves for later is written in it.
- Only the maintainer changes this page.
