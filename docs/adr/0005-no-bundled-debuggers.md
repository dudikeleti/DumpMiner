# 0005. Do not redistribute debuggers

- Status: Accepted
- Date: 2026-12-05

## Context

Some analyses are easier with an external debugger engine such as cdb/DbgEng or
LLDB, but their licenses do not allow redistribution with DumpMiner.

## Decision

DumpMiner never bundles cdb, DbgEng or other debugger engines. External
debuggers are used only if the user has installed them, and every core analysis
works without them.

## Consequences

- The engine is built on ClrMD and the dump file itself.
- Features that depend on an external debugger are optional and say what they need.
