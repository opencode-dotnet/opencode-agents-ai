# OpenCode Agents AI Change Log

This document outlines the changes, updates, and important notes for the OpenCode MAF provider.
Each released version links straight to its GitHub Release tag.

## [Unreleased]

- Added `OpenCodeAgent` for Microsoft Agent Framework workflows, with regular and streaming
  runs, session reuse and resume by ID, a permission callback and tags on the caller's activity.
- Updated `OpenCodeDotNet.Sdk` to 2.1.1, which pins OpenCode 2.4.3. The SDK retries ordinary
  live-event connection failures until the subscription ends; callers own the run's deadline.
- Updated the downlevel `System.Text.Json` pin to 10.0.16 to address
  [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and
  [GHSA-mr7c-36pq-2g89](https://github.com/advisories/GHSA-mr7c-36pq-2g89).
  `Microsoft.Bcl.AsyncInterfaces` moves to 10.0.16 to meet the updated JSON package's downlevel
  requirement. `System.Threading.Channels` moves to 10.0.16 to keep the downlevel servicing pins current.
