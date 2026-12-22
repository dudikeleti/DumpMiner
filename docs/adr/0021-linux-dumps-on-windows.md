# 0021. Read Linux dumps on Windows with Microsoft's own DAC

- Status: Accepted
- Date: 2026-12-22
- Supersedes: the rule against cross-OS analysis in
  [0004](0004-supported-runtimes-and-hosts.md)

## Context

Services run in Linux containers, and many of the people who look into them work on
Windows. [ADR 0004](0004-supported-runtimes-and-hosts.md) refused such a dump until
it could be read reliably, and expected that to need an engine on the matching
system.

Microsoft builds the DAC of every Linux runtime it releases a second time, to run on
Windows, and its symbol server serves it under the Linux runtime's build ID. ClrMD
asks for it and can use it. Two rules of DumpMiner stood in the way: every dump of
another system was refused before the search, and a DAC without the version stamp of
[ADR 0013](0013-download-dacs-into-a-verified-cache.md) could not be tied to its
runtime, because a DAC built for Windows keeps version and commit in its version
resource instead.

## Decision

- A dump of another system is searched for as any other one when ClrMD knows a key
  for a DAC that runs here. Only a runtime without one is refused, with
  `cross-platform` and what was asked.
- No .NET installation on this machine is searched for that DAC: an installation
  holds the DAC of its own system only.
- The DAC is verified as every other one: its version and commit, read from the
  version resource, must be those stamped into the dump's runtime, and Windows checks
  its signature.
- The runtime's own native files are downloaded by the build ID the dump records, so
  that frames in them have names and `modules` gives their version.
- A runtime assembly that the server has only as built for another system is taken
  from Microsoft's package of the runtime on nuget.org. Of the 172 assemblies of
  .NET 10.0.16, 33 have the timestamp and size of their macOS build, and the server
  keeps one file under the key of both. In all 82 such pairs among the builds of
  .NET 10.0.9 for six systems, metadata and IL are the same but for their place in
  the file, and native code is not. So the file is compared with the
  machine in the header the dump holds, and where the package cannot be had, only
  its metadata and IL are read. nuget.org is asked only along with Microsoft's
  symbol server: who names another server has chosen where requests go.
- The reports are held to those of Linux: CI writes the corpus on Linux, reads it on
  Windows, and fails on any value that differs, as
  [ADR 0020](0020-same-reports-on-another-computer.md) does for a second Linux
  machine.

Not chosen:

- A Linux engine in WSL or a container: it needs a setup the user has to know about,
  and gives no more than the DAC does.
- Reading the runtime's data through its own data contracts, without a DAC. It would
  open every pair of systems, macOS among them, but .NET 10 publishes only part of
  the contracts that takes.

## Consequences

- A Linux dump of a .NET that Microsoft did not build, such as a distribution's own
  package, still needs Linux.
- Opening one needs the symbol server once for each runtime build.
- Dumps from Alpine and from Arm64 Linux open on Windows as well, though DumpMiner
  has no build for either: each of 22 such dumps gave the analysis that DumpMiner,
  built from source, gave on their own system.
- Linux and macOS open the dumps of their own system only, as nobody publishes a DAC
  that runs there and reads another system's.
