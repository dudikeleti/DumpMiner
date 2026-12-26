# Architecture decision records

Each record describes one significant decision: the context, what was decided,
and the consequences. Records are numbered in the order they were written and
are never renumbered. A decision that changes is not edited; a new record
supersedes it and links back.

| # | Decision | Status |
|---|---|---|
| [0001](0001-rewrite-in-place.md) | Rewrite DumpMiner 2.0 in this repository and preserve 1.x | Accepted |
| [0002](0002-license-and-contributions.md) | Apache License 2.0, with a Developer Certificate of Origin | Accepted |
| [0003](0003-local-first.md) | Local-first: dumps never leave the user's machine | Accepted |
| [0004](0004-supported-runtimes-and-hosts.md) | Supported runtimes and hosts, including .NET Framework on Windows | Accepted; Linux dumps on Windows superseded by 0021 |
| [0005](0005-no-bundled-debuggers.md) | Do not redistribute debuggers | Accepted |
| [0006](0006-platform-and-dependencies.md) | Build on .NET 11, ClrMD and the MCP C# SDK | Accepted |
| [0007](0007-deterministic-rule-engine.md) | A deterministic rule engine is the source of every finding | Accepted |
| [0008](0008-model-agnostic-ai.md) | AI is optional, model-agnostic and evidence-bound | Accepted |
| [0009](0009-desktop-app-and-ux-principles.md) | A desktop app as the primary interface, and its UX principles | Accepted |
| [0010](0010-labelled-dump-corpus.md) | A generated, labelled dump corpus is the basis for testing and accuracy | Accepted |
| [0011](0011-verify-dac-by-build-identity.md) | Verify the DAC by runtime build identity, not by version | Accepted |
| [0012](0012-analysis-report-contract.md) | The analysis report is a versioned JSON contract | Accepted; versioning superseded by 0015 |
| [0013](0013-download-dacs-into-a-verified-cache.md) | Download DACs from symbol servers into a verified cache | Accepted |
| [0014](0014-rule-out-only-what-the-dump-holds.md) | A rule rules out a problem only when the dump holds what it reads | Accepted |
| [0015](0015-contract-1-0.md) | Version 1.0 of the JSON contract, and how it may change | Accepted |
| [0016](0016-one-engine-process-per-dump.md) | Front ends analyse each dump in its own engine process | Accepted |
| [0017](0017-desktop-shell-tauri-with-dotnet-host.md) | The desktop app is a Tauri shell over a .NET host | Accepted |
| [0018](0018-desktop-host-protocol.md) | The desktop page talks to a .NET host through the shell | Accepted |
| [0019](0019-desktop-page-stack.md) | The desktop page is React with React Aria Components, typed from the schemas | Accepted |
| [0020](0020-same-reports-on-another-computer.md) | A dump gives the same reports on a computer that did not write it | Accepted |
| [0021](0021-linux-dumps-on-windows.md) | Read Linux dumps on Windows with Microsoft's own DAC | Accepted |
| [0022](0022-heap-queries-are-data.md) | A heap query is data, read strictly | Accepted |
| [0023](0023-what-was-null-is-shown-or-not-said.md) | What was null is shown by the dump, or not said | Accepted |
| [0024](0024-other-objects-are-counted-not-blamed.md) | Other objects are counted, and chance is ruled out before one thing is said to go with another | Accepted |

## Format

```markdown
# NNNN. Title

- Status: Proposed | Accepted | Superseded by NNNN
- Date: YYYY-MM-DD

## Context
## Decision
## Consequences
```

A record is Accepted once the maintainer approves it.
