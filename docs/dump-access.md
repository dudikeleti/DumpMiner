# Opening dumps

To read the .NET runtime in a dump, DumpMiner needs that runtime's data access
component (DAC): a native library built for the exact runtime build that wrote
the dump. DumpMiner finds it with no setup in most cases.

## Where the DAC comes from

DumpMiner tries, in order:

1. The DAC given with `--dac`. It is used as is, without verification.
2. The runtime directory recorded in the dump, if it exists on this machine and
   holds the same runtime build.
3. The .NET runtimes installed on this machine, if one is the same build.
4. The symbol cache, then the symbol servers (Microsoft's public server by
   default).

A local runtime counts as the same build only when its build identity (GNU build
ID, Mach-O UUID, or PE timestamp and size) matches the one recorded in the dump.
Downloaded files are verified before they enter the cache and every time they are
used; see [ADR 0013](adr/0013-download-dacs-into-a-verified-cache.md).

The DAC must also be built for this machine's operating system and for the
architecture DumpMiner runs as. A dump of a process of another architecture, or of
another operating system, opens when a symbol server publishes a DAC that runs here
and reads it.

## Linux dumps on Windows

Microsoft builds a DAC that runs on Windows for the .NET it builds for Linux, and
publishes it on its symbol server under the Linux runtime's build ID. So a Linux
dump opens on Windows as a Windows one does, with nothing to install or choose: the
DAC, the runtime's own libraries and its assemblies are downloaded once and kept in
the cache. The reports are the ones DumpMiner on Linux gives, and the tests hold
them to that, field by field. Dumps from Alpine and from Arm64 Linux open the same
way.

- The program's assemblies come from `--program`, as on any computer that did not
  write the dump ([below](#a-dump-from-another-computer)).
- Functions of the system's own libraries, such as `libc.so.6`, have names when the
  folder holds a copy of the file, from the image or the machine the process ran
  on. Without it a frame shows the library and the offset in it.
- A .NET that somebody else built, such as the one in a Linux distribution's own
  packages, has no such DAC. Its dumps open on Linux only, and the error is
  `cross-platform`.
- Offline, the first open needs the files in the cache; the error names them.

Nobody publishes a DAC that runs on Linux or macOS and reads another system's
dumps, so there a dump opens on the system it was taken on.

## A dump from another computer

A dump written without all memory leaves out the pages the process never changed,
because the files they came from still hold them. That is most code: a heap or
mini dump on Linux and macOS holds little of the program's assemblies, and a heap
dump the runtime writes on Windows holds none. On the computer that wrote the dump
DumpMiner reads those files where the dump records them. On another computer they
are not there, and symbol servers have only the files of .NET itself, so the rules
that read code check less, and `method`, `decompile` and `modules --extract` have
nothing to read for the program's own assemblies.

A Windows heap dump leaves out the names in those files too. The runtime's own records
in the dump still tell the types, their fields and what they refer to, so sizes,
references and values are the same as with the files, and the names are what is missing:
a type is shown as `Shop.dll!0x02000005`, a method as `Shop.dll!0x06000012` and a field
as `0x04000007`, by its token in the file's metadata. Where a rule needs a name to
decide, its outcome is `inconclusive` with the reason `image-not-found`, or the finding
says so, and both name the file.

Give the folder that holds them, such as the program's publish folder or its build
output, with `--program`:

```shell
dumpminer analyze crash.dmp --program ./publish
```

- The folder and its subfolders are searched by file name, for the assemblies, the
  native libraries and the PDBs the dump lacks. A folder that a link leads to is
  not entered, and at most 200,000 files are looked through.
- A file is used only when it is the build the dump records: the same PE timestamp
  and image size, GNU build ID, or PDB ID. Another build of the same name is left
  alone and said to be one, so give the files of the release that ran, not a new
  build of the same source.
- The files are read. None of their code runs, and the DAC is never taken from
  this folder, because a DAC is code that DumpMiner loads. `reproduce` is the
  exception: its `--program` also names the build that it runs in its sandbox.
- The file at the path the dump records comes first when this computer has the
  same build there; the symbol cache and servers come after the folder.

`info` says what is missing: `programFiles` in the JSON of every report about a
dump counts the program's assemblies (`modules`), those whose code can be read
whole, from the dump or a file (`readable`), and names the others (`notFound`),
each with how many of them have the name (`count`), whether the folder holds another
build of it, and whether the program loaded it from memory (`loadedFromMemory`): no
file has such an assembly, and on Windows only a full dump holds its code. With the
program's files, the analysis on another computer is the one of the computer that
wrote the dump; the tests hold it to that, field by field.

`investigate` and `mcp` take the same option, for every dump they open; an agent
can also name the folder for one dump, as `open_dump`'s `programFolder`; and the
desktop app offers to choose it when files are missing.

## Options

Every command that opens a dump takes the same options for it.

| Option | Effect |
|---|---|
| `--symbol-server <url>` | Symbol server to use instead of Microsoft's. Repeat it to query several servers in order. HTTPS only, except for a server on this machine. |
| `--symbol-cache <dir>` | Cache directory. The layout is the standard `<file>/<index>/<file>`, so an existing symbol cache can be reused. |
| `--offline` | Use only this machine and the cache; never access the network. |
| `--dac <file>` | Use this DAC. |
| `--program <folder>` | Folder with the program's files, for the code the dump leaves to them; see [A dump from another computer](#a-dump-from-another-computer). |
| `--no-verify-dac-signature` | On Windows, skip the DAC signature check (for DACs from a trusted source). |

A download is tried a second time when the connection was refused or cut, or the
server answered that it is busy, and `dacNotes` or `symbolNotes` in the JSON says
so. When the second try fails too, that server's other files are tried once, until
it answers again.

The default cache is `DumpMiner/symbols` under the user's local application data
folder. Several DumpMiner processes can share a cache: one downloads a file while
the others wait for it, by a lock in the cache's `.locks` folder. On Linux and
macOS DumpMiner creates its cache folders so that only the user can write to them,
because a DAC is code that DumpMiner loads. It refuses a cached file when every
user can write to it or to a folder of the cache, but it does not check who owns
them: give `--symbol-cache` only a folder that no untrusted account can write to.

The same cache serves module images that a dump lacks, which the runtime reader
needs for metadata in heap and mini dumps. Only files directly in a runtime
version folder of a .NET installation recorded in the dump
(`shared/Microsoft.*/<version>`, or `Microsoft.NET/Framework*/<version>` for .NET
Framework) are requested from symbol servers, by file name, timestamp and size.
Every other module is taken from this machine, the folder `--program` names or the
cache, so its name never leaves the machine. That includes the application's own assemblies, also when they
are in the global assembly cache or in ASP.NET's temporary files, which are inside
`Microsoft.NET`. `info --json` lists what was fetched or
refused for module images in `symbolNotes`.

A symbol server cannot always tell two builds of a runtime module apart: about a
fifth of .NET's assemblies have the same name, timestamp and size built for Linux
and for macOS, and one of the two is kept for both. Their metadata and IL are the
same, their native code is not. DumpMiner compares the file with the header in the
dump, and when it is the other one, takes the right one out of Microsoft's package
of that runtime on nuget.org, such as
`Microsoft.NETCore.App.Runtime.linux-x64`, reading only that file's part of the
package. nuget.org is asked only when Microsoft's public symbol server is among
the servers asked. Without it, the metadata and IL of the other file are used and
its native code is not: `method` then says why it has no disassembly.

## Machines without network access

Run `dumpminer info <dump> --offline`. If the DAC is missing, the notes name the
exact cache path to copy it to and the URL it can be downloaded from on another
machine. For a .NET 10 dump, also copy the runtime binary the notes name
(`libcoreclr.so`, `libcoreclr.dylib` or `coreclr.dll`): DumpMiner reads its
version stamp to confirm that the DAC belongs to the same build.

On Windows, the DAC signature check is done by Windows and includes certificate
revocation, which can contact the certificate authority's servers even with
`--offline`. Without network access and without revocation data cached by Windows,
the check can fail; for a DAC from a trusted source, use `--no-verify-dac-signature`.

## How the DAC was verified

`info --json` reports where the DAC came from in `dac.source`:

| Source | Meaning |
|---|---|
| `user-specified` | Given with `--dac`. |
| `runtime-directory` | The runtime directory recorded in the dump. |
| `installed-runtime` | A .NET runtime installed on this machine. |
| `symbol-cache` | The symbol cache. |
| `symbol-server` | Downloaded from a symbol server during this run. |

and how it was matched to the dumped runtime in `dac.verification`:

| Verification | Meaning |
|---|---|
| `build-identity` | The DAC, or the runtime next to it, has the build identity recorded in the dump. |
| `same-version-and-commit` | The DAC has the same version and source commit stamp as the dumped runtime. |
| `symbol-server-index` | The symbol server publishes the DAC under the runtime's build identity; nothing else could be checked. |
| `none` | The DAC was given with `--dac`. |

## macOS cores with threads saved without registers

A macOS core lists each thread's saved registers and, separately, each thread's
ID and stack pointer. ClrMD pairs the two by stack pointer, so it cannot open a
core in which two threads were saved with the same one. `createdump` can save a
thread whose registers are all zero but its status flags, and two such threads
share stack pointer 0. DumpMiner opens such a core with those threads' registers
hidden from ClrMD. Their stacks then count as not scanned, like any stack
DumpMiner cannot read, and ClrMD reads the core without its memory-mapped
reader, which reads a large heap faster. A core in which threads that have
registers share a stack pointer still fails to open (`dump-unreadable`).

## Errors

When a runtime cannot be opened, `info` exits with code 1, and the JSON output
has `error` (a message) and `errorCode`:

| errorCode | Meaning | What to do |
|---|---|---|
| `cross-platform` | The dump comes from another operating system, and no DAC that runs on this one reads it. On Windows, a Linux dump whose .NET Microsoft did not build. | Open it on that OS, for example in a container or VM. |
| `cross-architecture` | The dumped process has another architecture, and no DAC that runs in this process and reads it was found. | DumpMiner is published for x64 on Windows and Linux and for Arm64 on macOS. For a dump of another architecture, such as a 32-bit (x86) process, use dotnet-dump for that architecture, or a debugger of that architecture with SOS. |
| `dac-not-found` | No DAC for this build on this machine, and the symbol servers that were asked do not have it. | Pass it with `--dac`, or add the server that has it with `--symbol-server`. |
| `runtime-not-identified` | The dump records neither a build identity that a runtime on this machine matches nor a key to ask the symbol servers for the DAC, so they were not asked. A damaged dump is the usual cause. | Pass the DAC of the same .NET build with `--dac`. |
| `dac-unavailable-offline` | Not on this machine or in the cache, and offline. | Run without `--offline`, or copy the file to the path in the notes. |
| `dac-fetch-failed` | A server could not be reached or sent a file that failed verification, or a cached copy could not be trusted or replaced. | The notes say what failed; check the network or proxy, or the cache folder's permissions. |
| `dac-signature-rejected` | The DAC failed the Windows signature check. | If it comes from a trusted source, use `--no-verify-dac-signature`. |
| `dac-load-failed` | A DAC was found but the runtime could not be opened with it. | See the message and notes. |
| `dump-truncated` | The dump file is shorter than its own headers describe. The runtime is not opened, and no DAC is looked for. | Copy the dump again, or take a new one. |
| `no-managed-heap` | The DAC opened the runtime but found no managed heap in it: the runtime had not started, or not finished starting, when the dump was written, or the dump lacks or damages its memory. The DAC answers both alike, so DumpMiner cannot tell which. A process can load a runtime it does not start: a dump of IIS Express hosting an ASP.NET Core app in process holds .NET Framework with no managed heap next to the app's .NET runtime. | Nothing, when the process never ran code in this runtime. If it did, capture the dump again. |

### Incomplete and other files

Before ClrMD reads a dump, DumpMiner checks the file against its own headers:
where the last ELF program header's bytes end, the last minidump stream or
memory range, or the last Mach-O segment. A file that is shorter was cut short,
as when a copy or download stopped early, and its message says so: "This dump
file is incomplete: it has 41,328,640 of the 82,657,280 bytes its headers
describe." When the cut leaves the runtime listed, `info` reports it with
`errorCode` `dump-truncated` and `analyze` reports the dump as not analysed;
when it cuts the headers themselves, or leaves no runtime, the command fails
with the error `dump-truncated` (exit code 2). Headers that contradict
themselves, with ranges that overlap or leave large gaps, are damage rather than
a measure of the file, and do not count as a cut.

DumpMiner does not open the runtime of a cut dump, however little is missing.
What remains can still open, and then answers wrongly: a deadlock dump without
its last 1% opened, and its analysis named the wrong type as the lock that
deadlocked.

An empty file fails with `dump-unreadable` and "This file is empty.", and a
file that does not start with a minidump, ELF core or Mach-O core header with
"This file is not a memory dump", whose hint names the dumps DumpMiner reads.
