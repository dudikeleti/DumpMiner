# 0020. A dump gives the same reports on a computer that did not write it

- Status: Accepted
- Date: 2026-12-22
- Builds on: [0011](0011-verify-dac-by-build-identity.md), files matched by build
  identity, and [0013](0013-download-dacs-into-a-verified-cache.md), the symbol
  cache

## Context

Production dumps are read on another computer than the one that wrote them. A dump
written without all memory leaves out the pages the process never changed, so most
of the program's code stays in its files. Symbol servers have the runtime's files
and not the program's. Read this way, the labelled corpus lost 6 of the 26 async
hangs that need the program's IL, with nothing in the report that said which files
would have helped. No test saw it, because every test read a dump on the machine
that had just written it.

## Decision

- Every command that opens a dump takes one folder with the program's files,
  `--program`, as do the MCP server and the desktop app. A report about a dump says
  how many of the program's modules could be read and names the others.
- A file from the folder is used only when its build identity is the one the dump
  records. Another build is named in the report and never read in its place.
- The folder gives data only. The DAC is code that DumpMiner loads, so it still comes
  only from a .NET installation, the verified cache or `--dac`.
- The folder is searched after the path the dump records and before the cache and the
  symbol servers.
- What is read on another computer is held to what the computer that wrote the dump
  reads: CI writes the corpus on one runner, reads it on another, and fails on any
  value that differs between their reports, apart from where and when the tool ran.

Not chosen:

- Looking for the files next to the dump without being told: a folder of downloads
  can hold another release, and what was searched would not be visible to the user.
- A list of folders: a publish folder holds what one process ran, and its subfolders
  are searched. A list can be added without breaking the option.
- Accuracy thresholds alone for the second computer: they hide a value that is lost
  without changing a verdict. Equal reports imply equal accuracy.

## Consequences

- The program's files must be kept for each release, as its PDBs should be.
- The files of an app published as a single file cannot be matched, because the
  bundle holds them inside one executable.
- The corpus is passed between two CI jobs through the cache. An artifact would make
  the dumps public.
