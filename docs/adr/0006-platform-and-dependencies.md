# 0006. Build on .NET 11, ClrMD and the MCP C# SDK

- Status: Accepted
- Date: 2026-12-05

## Context

At the time of writing, .NET 10 (LTS) is at 10.0.15 and .NET 11 (STS) was
released on 2026-11-10. Both reach end of support on the same date,
2028-11-14, so choosing the LTS release gives no longer support.

.NET 11 ships C# 15, whose union types and closed hierarchies fit the engine's
data model (a finding's evidence is one of a closed set of kinds), and
System.Text.Json can serialize unions.

## Decision

- All projects target `net11.0` with the SDK pinned in `global.json`.
- Dumps are read with ClrMD (Microsoft.Diagnostics.Runtime) 4.2.
- The MCP server is built on the official MCP C# SDK.
- AI integrations use Microsoft.Extensions.AI (see 0008).

Verified before this decision: ClrMD 4.2 and the MCP C# SDK 2.4 build on
`net11.0`, and ClrMD reads dumps of .NET 10 and .NET 11 processes from both a
.NET 10 and a .NET 11 host.

## Consequences

- Users of the framework-dependent command-line tool need the .NET 11 runtime.
  Self-contained builds are published so that no runtime is required.
- The project moves to the next LTS release (expected as .NET 12) before
  2028-11-14.
