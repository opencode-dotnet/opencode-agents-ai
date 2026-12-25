# Playground

Runnable apps that show what an application can do with OpenCode through Microsoft Agent Framework. Each folder has its own README.

## Choose your path

| I want to | Scenario | Shape |
|---|---|---|
| Watch two agents and a .NET step fix a bug together | [Workflow](workflow/) | Web page with Aspire |
| Ask a person before the agent runs a command | [Permission prompt](permission-prompt/) | Console app |
| Use a model behind my own address and key | [Own model endpoint](own-endpoint/) | Console app |

## Prerequisites

- The .NET SDK that [global.json](../global.json) selects.
- OpenCode on your `PATH`, with a model provider connected, as the [main README](../README.md#try-it-in-your-application) describes. The workflow
  scenario also runs without a model, with prepared answers.

These apps use your own OpenCode with your logins. A model costs money, and its provider reads what the agent reads.
