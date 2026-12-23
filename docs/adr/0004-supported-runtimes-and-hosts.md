# 0004. Supported runtimes and hosts, including .NET Framework on Windows

- Status: Accepted; its rule against cross-OS analysis is superseded by
  [0021](0021-linux-dumps-on-windows.md) for Linux dumps on Windows
- Date: 2026-12-05

## Context

Analysing a dump requires the runtime's data access component (DAC), a native
library built for the same runtime build and loadable on the analysing machine.
Many production systems still run .NET Framework, mostly ASP.NET on IIS.

## Decision

- .NET (Core) dumps are supported on Windows, Linux and macOS hosts, for dumps
  taken on the same operating system as the host.
- .NET Framework dumps are in scope, analysed on Windows hosts only.
- Cross-OS analysis (for example a Linux dump on a Windows host) is not supported
  until it can be done reliably, for example through a remote engine running on
  the matching OS.

## Consequences

- The test corpus must include .NET Framework cases, generated on Windows.
- The engine refuses cross-OS dumps with a clear message instead of failing later.
