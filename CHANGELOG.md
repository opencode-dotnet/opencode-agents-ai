# OpenCode Agents AI Change Log

This document outlines the changes, updates, and important notes for the OpenCode MAF provider.
Each released version links straight to its GitHub Release tag.

## [Unreleased]

- Added `OpenCodeAgent` for Microsoft Agent Framework workflows, with regular and streaming
  runs, session reuse and resume by ID, a permission callback and tags on the caller's activity.
  A run waits for the background work that its prompt starts and returns the answers that follow it.
  It ends with an error when the server goes away and does not come back.
- Updated `OpenCodeDotNet.Sdk` to 2.2.0, which pins OpenCode 2.6.6. Callers own the run's deadline.
  It also masks sensitive ticket, secret and authorization values in affected models' `ToString()` output.
- The agent waits for listed child jobs even after rejecting a permission request without feedback.
  OpenCode now treats a turn stopped by that rejection as a user interruption and tries to notify the parent.
- If a permission callback fails, the agent rejects without sending feedback to the model.
  With no callback configured, it still sends an explanation.
- Updated the downlevel `System.Text.Json` pin to 10.0.16 to address
  [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and
  [GHSA-mr7c-36pq-2g89](https://github.com/advisories/GHSA-mr7c-36pq-2g89).
  `Microsoft.Bcl.AsyncInterfaces` moves to 10.0.16 to meet the updated JSON package's downlevel
  requirement. `System.Threading.Channels` moves to 10.0.16 to keep the downlevel servicing pins current.
