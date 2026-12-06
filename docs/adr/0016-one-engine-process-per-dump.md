# 0016. Front ends analyse each dump in its own engine process

- Status: Proposed
- Date: 2026-12-06
- Builds on: [0006](0006-platform-and-dependencies.md), which chose the MCP C#
  SDK, and [0012](0012-analysis-report-contract.md), whose documents the engine
  returns

## Context

The command-line tool analyses one dump and exits, so a crash costs one command.
The MCP server and the planned desktop app are long-lived: one process serves
many dumps, for an agent or a person who expects it to stay up.

Reading a dump runs the .NET runtime's data access component (DAC), native code
that trusts the dump's memory. On a damaged dump it can crash the process that
loads it, which no managed code can catch, or never return: on one corrupted
corpus dump, the DAC did not finish reading a type's fields in two minutes. A DAC
of the wrong build crashed the process with a segmentation fault in our tests.
ClrMD also reported a cut-short dump as `OutOfMemoryException` until DumpMiner
translated it.

An agent opens dumps it is given, which may be truncated uploads or the dumps of
processes that crashed because their memory was corrupt.

## Decision

- A front end never reads a dump in its own process. It starts one engine
  process per open dump (`dumpminer engine`) and talks to it with JSON-RPC 2.0,
  one JSON object per line, over the engine's standard input and output, as
  [The engine protocol](../engine.md) describes.
- The engine returns DumpMiner's published JSON documents, unredacted. Each front
  end applies its own privacy rules before anything leaves it.
- When an engine ends during a request, the front end reports `engine-crashed` for
  that request, keeps serving, and starts a new engine for the same dump on its
  next request. An engine that does not answer a cancelled request within a grace
  period is ended the same way, because native code can loop as well as crash. A
  front end bounds how long a request may run, since a client may never cancel it.
- `dumpminer mcp` is the first front end built this way; the planned desktop app
  will use the same protocol and the same .NET client, `EngineClient`.

## Consequences

- A dump that crashes the DAC or makes it loop costs one request, not the server.
  Tests check this with engines that crash or hang on request, and CI with 50 truncated
  and corrupted dumps.
- Each open dump costs a process and its own copy of the dump's indexes; the MCP
  server limits open dumps (4 by default) and closes the one used least recently.
- Requests to one dump are served one at a time. Requests to different dumps run
  in parallel, in different processes.
- Every result crosses a process boundary as JSON, so a front end can only use
  what the published documents carry.
- The protocol is a contract of its own, versioned by `protocolVersion`, which a
  front end checks when the engine starts.
