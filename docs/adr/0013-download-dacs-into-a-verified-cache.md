# 0013. Download DACs from symbol servers into a verified cache

- Status: Proposed
- Date: 2026-12-05

## Context

[ADR 0011](0011-verify-dac-by-build-identity.md) finds the DAC on the analysing
machine and falls back to ClrMD's own lookup when no local runtime matches. This
decision refines ADR 0011 by replacing that fallback; the local search is unchanged. A
production dump is usually analysed on a machine that never ran that exact
runtime build, so that fallback is the common path, and in ClrMD 4.2 it:

- downloads the DAC without checking it against the dump;
- writes the cache in place, so an interrupted download becomes a cache hit;
- returns any file with the DAC's name from the root of the cache, whatever its
  build;
- downloads module images through the same locator whenever the dump lacks their
  pages, even when the user wants no network access.

A DAC from another build is not a harmless mismatch: loading the .NET 11 DAC for a
.NET 10 Linux dump crashes the process with a segmentation fault.

Linux and macOS symbol servers index the DAC under the runtime's build ID, not its
own, and a Linux heap dump does not contain the DAC's build ID either. What ties a
DAC to a runtime is the version stamp that every runtime binary embeds
(`@(#)Version <file version> @Commit: <source commit>`): the runtime, DAC and DBI
of one build carry the same stamp. .NET 11 keeps the runtime's stamp in a data
page that heap dumps include; .NET 10 does not.

## Decision

DumpMiner fetches DACs itself, after the local search of ADR 0011 finds nothing.

- Keys follow the Simple Symbol Query Protocol and come from the libraries ClrMD
  lists for the dumped runtime, so the per-platform key rules stay in one place.
  Module names from the dump are untrusted and are refused if they could leave the
  cache directory.
- Downloads use HTTPS (plain HTTP only on the local machine) and go to a temporary
  file that is moved into the cache only after it passes verification. Cached
  files are verified again on every use, and a file that fails is removed.
- Verification, from strongest to weakest, is reported with the result:
  - build identity: the DAC is indexed by its own build identity, which matches;
  - same version and commit: the DAC carries the runtime's version stamp, read
    from the dump or from the runtime binary fetched by the dumped build ID;
  - symbol server index: no stamp is available, so the symbol server key is the
    only link; the file must still be a complete library for this machine.
- The cache uses the standard layout (`<file>/<index>/<file>`), defaults to a
  per-user directory that only the user can write on Unix, and can be pointed at an
  existing symbol cache.
- Offline mode uses only this machine and the cache. When a file is missing, the
  error names the exact cache path to copy it to and the server URL it comes from,
  so air-gapped machines can be supplied by hand.
- ClrMD's file locator is replaced by the same store, so module images it fetches
  for missing pages follow the same rules and the offline setting, and are
  reported with the dump. As [ADR 0003](0003-local-first.md)
  requires, only files in a runtime version folder of a .NET installation recorded
  in the dump, and runtime
  libraries indexed under the runtime's build ID, are requested from servers; the
  application's own modules come from the machine or the cache only. ClrMD's own
  locator requested every missing module.
- Failures carry a stable error code for programs and agents, next to the human
  message: cross-platform dump, cross-architecture dump, DAC not found, DAC
  unavailable offline, DAC fetch failed, DAC signature rejected and DAC load
  failed. Their names on the
  wire belong to the JSON contract, not to this decision.

## Consequences

- `dumpminer info` opens a dump of any released runtime build with no setup, on
  the same operating system, when the symbol server is reachable.
- A wrong DAC in the cache is rejected with a message instead of crashing the
  process, whenever a version stamp is available.
- The first download of a .NET 10 runtime's DAC also downloads that runtime's
  binary (a few megabytes) to read its stamp; both are cached.
- With only the symbol server key as evidence, a wrong file published under the
  right key can still crash the process. Microsoft's server is trusted for this;
  other servers are the user's choice.
