# Vision

Date: 2026-12-25

**OpenCode as a first-class agent in Microsoft Agent Framework: what an application can do with an agent
there, it can do with OpenCode. What makes OpenCode a coding agent stays its own.**

## Who it is for

.NET engineers who build their own agent applications with Microsoft Agent Framework (MAF) and want
OpenCode to do the coding work in them. They design the workflow, choose the models and grant the
permissions. OpenCode becomes one more `AIAgent` beside their other agents and their own code.

## What done means

[Feature parity](architecture/feature-parity.md) has two lists:

- **The floor: what Microsoft's Copilot provider offers.** Every row is proven, or the maintainer has dropped it
  because OpenCode cannot support it.
- **What a user of the framework expects of an agent.** Every row says whether it works, works in another way or does
  not work, with a test or a link.

## What it is not

- Not a workflow engine, a review loop, a user interface or a hosting model. MAF and the application
  own those.
- Not a second harness. OpenCode keeps its own tools, context and sessions.
- Not defined by its examples. An example shows the package, stays small and never sets its scope.

## How it is used

- Every design, plan and brief starts with the bold sentence above, word for word, and names the
  rows of the two lists that it serves.
- Work that serves no row starts only when the maintainer decides so.
- What a design, plan or brief leaves out or leaves for later is written in it.
- Only the maintainer changes this page.
