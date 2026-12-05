# 0011. Verify the DAC by runtime build identity, not by version

- Status: Accepted
- Date: 2026-12-05

## Context

To read a dump, ClrMD needs the DAC of the exact runtime build that produced it.
ClrMD 4.2 reads the runtime version of .NET 10 and .NET 11 Linux dumps as 0.0.
As a result:

- it does not find the DAC by itself;
- given the correct DAC explicitly, it rejects it as mismatched;
- when a DAC from a different build is forced, it fails later with unrelated
  errors or can return corrupt data.

## Decision

DumpMiner finds the DAC itself and verifies it by build identity. A DAC is used
only if the runtime library next to it has the same GNU build ID (ELF), LC_UUID
(Mach-O) or PE timestamp and image size as the runtime recorded in the dump.
The search covers the runtime directory recorded in the dump, then the .NET
installations on the machine. Only if nothing matches does DumpMiner fall back to
ClrMD's own lookup, which may use a symbol server. The user can always pass a
DAC explicitly.

## Consequences

- Dumps analysed on the machine that produced them, or on one with the same
  runtime installed, work with no configuration.
- A DAC from another build is never loaded silently.
- The runtime version can be unknown even when analysis works; it is reported as
  unknown rather than guessed.
