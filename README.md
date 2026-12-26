<p align="center">
  <img src="desktop/src-tauri/icons-source/icon.svg" alt="" width="88">
</p>

<h1 align="center">DumpMiner</h1>

<p align="center">
  <b>Find out why a .NET process crashed, hung or ran out of memory, from its dump.</b><br>
  A verdict you can check: every claim links to the threads, stacks and objects in the dump behind it.
</p>

<p align="center">
  <a href="#install">Install</a> ·
  <a href="#quick-start">Quick start</a> ·
  <a href="#supported-dumps">Supported dumps</a> ·
  <a href="#for-ai-agents">For AI agents</a> ·
  <a href="docs/README.md">Documentation</a>
</p>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/report-dark.png">
  <img alt="The desktop app's report on a deadlock: the verdict names the two threads and the locked type, each a link to its evidence, then where it happens in the program's code, the finding and what to do about it." src="docs/images/report-light.png">
</picture>

> [!NOTE]
> **DumpMiner 2.0 is a rewrite**: a desktop app for Windows, macOS and Linux, a
> command-line tool and an MCP server. Version 1.x, the WPF app for Windows, is
> kept on the [`legacy/wpf`](https://github.com/dudikeleti/DumpMiner/tree/legacy/wpf)
> branch and the [`v1-wpf`](https://github.com/dudikeleti/DumpMiner/tree/v1-wpf) tag.

## Why DumpMiner

A dump usually holds the answer, but reading it takes debugger expertise: which
SOS or WinDbg commands to run, in which order, and what their output means. Most
tools show the data. DumpMiner says what it means, how sure it is, and what it
ruled out.

- **Deterministic rules decide.** Each [rule](docs/rules/README.md) has a stable
  ID (`DM0003`) and reports a finding with its part in the failure (cause,
  mechanism, symptom), a severity, a confidence and the evidence behind it. Each
  rule's page says what to do and when the rule can be wrong.
- **A clean result is informative.** Every rule reports its outcome, including the
  problems it ruled out and why. A rule that cannot decide, because the dump lacks
  what it reads, says so instead of reporting the problem absent.
- **AI is optional and checked.** A language model can explain the verdict or
  investigate further with DumpMiner's own tools. Every statement it makes is
  checked against the results it cites, and it never changes the verdict.
- **Local first.** DumpMiner never uploads a dump. A model on your machine is the
  default AI, and the app shows what a hosted model would receive before it sends
  anything.
- **Built for agents as much as for people.** Every reporting command writes
  versioned JSON, and an [MCP](https://modelcontextprotocol.io) server gives AI
  agents the same analysis with privacy defaults.

## What it finds

| Kind | Problems ([rules](docs/rules/README.md)) |
|---|---|
| Crashes | Unhandled exception ([DM0002](docs/rules/DM0002.md)) and exception in flight ([DM0001](docs/rules/DM0001.md)), with the expression that was null or zero, such as `order.Customer`, and where its value came from, how many other objects are without it and what sets those apart ([DM0015](docs/rules/DM0015.md)), which code sets it and which other code will fail the same way ([DM0016](docs/rules/DM0016.md)), stack overflow and `Environment.FailFast` ([DM0013](docs/rules/DM0013.md)), broken IL from a CLR profiler or an IL rewriter ([DM0014](docs/rules/DM0014.md)), unobserved task exception ([DM0009](docs/rules/DM0009.md)) |
| Native crashes | An access violation or another fault in native code, with the module and function where it faulted, the instruction, the address it touched and what is there (null, a garbage pointer, unmapped or reserved memory, the stack guard page), and the managed argument or local that likely passed the pointer; on Windows also an unhandled C++ exception with its type and message, a fail-fast with its reason, such as a stack buffer overrun, and a damaged native heap with what the heap found ([DM0013](docs/rules/DM0013.md)) |
| Hangs | Deadlock ([DM0003](docs/rules/DM0003.md)), lock contention ([DM0004](docs/rules/DM0004.md)), sync over async, UI threads included ([DM0006](docs/rules/DM0006.md)), thread-pool starvation ([DM0007](docs/rules/DM0007.md)), async calls that wait forever ([DM0010](docs/rules/DM0010.md)), blocked finalizer ([DM0005](docs/rules/DM0005.md)), excessive threads ([DM0008](docs/rules/DM0008.md)) |
| High CPU | Threads that run without waiting, as an endless loop or a backtracking regular expression does ([DM0011](docs/rules/DM0011.md)), exceptions thrown and caught by the thousand ([DM0012](docs/rules/DM0012.md)), a dictionary whose keys share a few hash codes ([DM0109](docs/rules/DM0109.md)) |
| Memory | Subscribers kept alive only by their subscriptions ([DM0100](docs/rules/DM0100.md)), collection that only grows, or whose keys never match ([DM0101](docs/rules/DM0101.md)), backlog in a queue without a limit ([DM0110](docs/rules/DM0110.md)), memory held by one root ([DM0102](docs/rules/DM0102.md)), finalization queue backlog ([DM0103](docs/rules/DM0103.md)), fragmented large object heap ([DM0104](docs/rules/DM0104.md)), timer leak ([DM0105](docs/rules/DM0105.md)), `HttpClient` created per use ([DM0106](docs/rules/DM0106.md)), memory cache without a limit ([DM0107](docs/rules/DM0107.md)), Entity Framework Core `DbContext` that tracks entities it is done with ([DM0108](docs/rules/DM0108.md)), native memory outside the runtime ([DM0200](docs/rules/DM0200.md)), the same assembly loaded or generated again and again ([DM0201](docs/rules/DM0201.md)) |

The rules find only the problems they know. For anything else, the explorer
below shows what the dump holds, without a verdict.

## What else it does

**Explore the dump.** The desktop app, the command-line tool and the MCP server
read what a debugger reads, without its commands:

- **Threads**: every thread's stack, grouped by identical stacks, with the
  program's own frames marked; one thread's frames with their IL offsets, source
  lines where symbols allow, arguments and locals with their values, and the
  objects each frame keeps alive, and on x64 Windows and Linux dumps the native
  frames between them, named from each module's symbols as a native debugger
  names them. Locks are drawn as a graph of who waits for whom, with a deadlock
  as a red loop. Also the thread pool's queues, the timers, and the chains of
  async calls that have not completed, runtime async in .NET 11 included, with
  whether each can still go on.
- **Heap**: live objects by type; an object's fields, elements or text, its
  header, which thread holds its lock, and the methods a delegate calls; the roots
  that keep it alive, what freeing it would free, and a graph of its references;
  its memory layout, byte by byte, with the header word bit by bit as the runtime
  that wrote the dump lays it out. Also two objects compared field by field, the
  exceptions on the heap, the finalizer queue, GC handles and heap segments.
- **Code**: any method on a stack as decompiled C#, as IL with its exception
  handlers and locals, and as native code grouped by the IL it came from, with the
  frame's instruction marked; and what the runtime kept of the compiled code: each
  tiered version, prologs and epilogs, where its GC information is, and its
  exception handlers as compiled. IL that a CLR profiler gave a method is shown
  beside the module's own and checked as the runtime would check it.
- **Modules**: the loaded assemblies and native modules, saved back as files, and
  on Linux and macOS the native libraries with their build IDs; what each PE
  module's file says about itself: its version and commit, PE headers, PDB, and
  whether it carries a signature; an assembly's references, types and members;
  and what the runtime keeps of loaded types: application domains, loader heaps,
  and a type's method table, slots and static fields with their values.
- **Go to anything**: <kbd>Ctrl</kbd> <kbd>K</kbd> opens a view, a thread, a type
  or a module, and tells what a pasted address or metadata token is: an object or
  a field inside one, a method table, a method descriptor, native code, a stack, a
  GC handle.

**Ask what the heap holds.** Which orders are paid and over 1,000, how many
objects each tenant has, which key was loaded a thousand times, which collections
are the biggest or nearly empty, what was disposed and is still alive, which web
requests have not finished: ten ready-made queries whose numbers you can change,
and your own by any field ([details](docs/heap-queries.md)).

**Find the code behind a value.** For any field, property or method of the dump,
.NET's own included: the code that sets it, the code that leaves it null, and the
code that uses it without a check for null
([details](docs/cli.md#usages-dump-member)).

**Find where memory goes.** The process's committed memory, each byte counted
once: managed heap, runtime, thread stacks, modules, mapped files, and native
memory nothing else accounts for ([details](docs/memory.md)). What keeps the heap alive, by root and
owner, from a dominator tree ([details](docs/retained-report.md)). What a fix
would free before you make it ([details](docs/whatif-report.md)).

**Compare dumps.** Given dumps of one process taken minutes apart, which types
grew and which chains of owners keep the growth alive ([details](docs/diff.md)).

**Rerun a crash.** The program's own frames of the dump's exception run again in a
sandbox, with the arguments and state the dump holds, to show which frame throws
it again, and whether a fixed build still does. On Linux and Windows; on macOS the
frames are read but not run ([details](docs/cli.md#reproduce-dump)).

**Ask AI.** Off until you turn it on, and experimental. Ask about the dump or
whatever is on screen; the model calls DumpMiner's tools, shows each call, and
answers with statements grouped as facts, conclusions and suggestions, each
linked to the results it rests on and rejected when they do not hold. The app
shows how often each measured model was right on the labelled corpus
([measured results](docs/investigate.md#measured-results)).
Models: [Ollama](https://ollama.com) on your machine (the default), OpenAI, or a
local server with an OpenAI-compatible API such as LM Studio, vLLM or llama.cpp.
The command-line tool can also use any other OpenAI-compatible service
([details](docs/ai.md)).

<table>
  <tr>
    <td width="50%"><img alt="The Threads view: threads 4 and 5 wait for each other's locks, drawn as a red loop, each lock named by its type, address and Name field." src="docs/images/wait-for-graph.png"></td>
    <td width="50%"><img alt="The Code view: the decompiled C# of the method a deadlocked thread is in, with the line it waits in marked, and where the frame is in the IL and the native code." src="docs/images/code.png"></td>
  </tr>
  <tr>
    <td><img alt="The Memory view: the process's committed memory as one bar split by category, then each category with its size and what it is." src="docs/images/memory.png"></td>
    <td><img alt="The Compare view on three dumps of a growing process: the chain from a static event to the objects that pile up, and a chart per growing type." src="docs/images/compare.png"></td>
  </tr>
  <tr>
    <td colspan="2"><img alt="The reference graph of a leaked object: the chain from a static event, through the event's delegate and its list of subscribers, to the object and the buffer it holds." src="docs/images/reference-graph.png"></td>
  </tr>
</table>

<sub>The desktop app on synthetic dumps from the project's [test corpus](corpus/README.md).</sub>

## Install

### Desktop app

With a package manager:

| System | Command |
|---|---|
| Windows x64 | `winget install DudiKeleti.DumpMiner` |
| macOS 14 or later, Apple silicon | `brew install --cask dudikeleti/tap/dumpminer` |

winget installs DumpMiner for your user account, without the SmartScreen prompt
that a downloaded installer gets. Homebrew installs it from DumpMiner's own tap,
puts `dumpminer` on your `PATH`, and removes the quarantine attribute so that
macOS opens the app without asking, which it tells you as it installs
([Package managers](docs/install.md#package-managers)).

Or download the latest release for your system:

| System | Download | Before the first start |
|---|---|---|
| Windows x64 | [Installer (`.exe`)](https://github.com/dudikeleti/DumpMiner/releases/latest/download/DumpMiner-windows-x64-setup.exe), installs for the current user without administrator rights | Not code-signed yet: SmartScreen asks you to confirm. |
| macOS 14 or later, Apple silicon | [Disk image (`.dmg`)](https://github.com/dudikeleti/DumpMiner/releases/latest/download/DumpMiner-macos-arm64.dmg) | Not notarized: allow the app once in System Settings > Privacy & Security. |
| Linux x64 | [`.deb`](https://github.com/dudikeleti/DumpMiner/releases/latest/download/DumpMiner-linux-x64.deb) for Debian and Ubuntu, or [`.rpm`](https://github.com/dudikeleti/DumpMiner/releases/latest/download/DumpMiner-linux-x64.rpm) for Fedora | None. |

Every file of each release, with its notes, is on the
[releases page](https://github.com/dudikeleti/DumpMiner/releases).

Each release lists `SHA256SUMS`, and each file can be checked with
`gh attestation verify <file> --repo dudikeleti/DumpMiner`. The app becomes one
of the programs that can open `.dmp` files (core dumps on Linux) without taking
over the default. It updates only when you choose "Check for updates"; it never
checks by itself.

### Command-line tool and MCP server

The command-line tool, `dumpminer`, which is also the MCP server, comes four
ways ([Installing DumpMiner](docs/install.md)), each self-contained, so none
needs .NET to run it:

- **With Homebrew on macOS**: the cask above links it into Homebrew's `bin`
  folder, on your `PATH`.
- **In each release**, as an archive for each system: extract it and run
  `dumpminer`.
- **As a .NET tool**: `dotnet tool install --global dumpminer`, with
  `--prerelease` for a release candidate. Installing it needs the .NET 10 SDK or
  later; it runs on Windows x64, Linux x64 with glibc and macOS on Apple
  silicon. Open a new terminal afterwards, so that `PATH` has it.
- **With the desktop app** from winget or a download, which does not add it to
  your `PATH`; it is at:

| System | Path |
|---|---|
| Windows | `%LOCALAPPDATA%\DumpMiner\host\dumpminer.exe` |
| macOS | `/Applications/DumpMiner.app/Contents/Resources/host/dumpminer` |
| Linux | `/usr/lib/DumpMiner/host/dumpminer` |

[Serving AI agents over MCP](docs/mcp.md#setting-up) sets it up in Claude Code,
Claude Desktop, VS Code and Grok Build.

## Quick start

**No dump at hand?** [Practise on one](docs/practice.md): each release has the dump of
a small program that crashed, with the program, the questions to ask and the answers.

**In the app**: open a dump with the file dialog, by dropping it on the window,
or with "Open with" from your file manager. The checks that read thread stacks
run first, so a first verdict comes before the heap checks end. Underlined words
open their evidence; the Memory, Compare, Threads, Heap, Modules and Code tabs
explore the dump. The Expert view adds addresses, OS thread IDs, every frame, and the SOS
commands that show the same evidence in dotnet-dump or WinDbg.

**On the command line**: every command runs without prompts.

```shell
dumpminer analyze app.dmp                          # the verdict, findings and evidence, as Markdown
dumpminer analyze app.dmp --json                   # the same report as JSON
dumpminer analyze app.dmp --format sarif -o app.sarif
dumpminer threads app.dmp                          # every thread's stack, grouped
dumpminer memory app.dmp                           # where the process's memory goes
dumpminer retained app.dmp                         # what keeps the heap alive, by owner
dumpminer diff app-1.dmp app-2.dmp app-3.dmp       # what grew between dumps, and what holds it
dumpminer investigate app.dmp -q "Why does checkout hang?"   # a model investigates with DumpMiner's tools
```

The [command-line documentation](docs/cli.md) lists every command, option, exit
code and output format.

## Supported dumps

| Dump of a process on | Format | Take it with | Open it on |
|---|---|---|---|
| Windows | Minidump (`.dmp`) | `dotnet-dump collect`, `procdump -ma` | Windows |
| Linux | ELF core | `dotnet-dump collect`, `createdump` | Linux, Windows |
| macOS | Mach-O core | `dotnet-dump collect`, `createdump` | macOS |

To have .NET write a dump when the process crashes, set
`DOTNET_DbgEnableMiniDump=1` and `DOTNET_DbgMiniDumpType=2` (a heap dump) in its
environment.

Runtimes:

- **.NET 10 and .NET 11** are tested: every scenario of the
  [labelled corpus](corpus/README.md) is captured on both, and CI checks the rules
  against it on Linux, Windows and macOS.
- **.NET 8** is tested on Linux and Windows, with every scenario but the few that need
  a later version. What a static field of a generic class holds is shown there as held by
  a GC handle, without the field's name.
- **.NET Framework 4.8** is supported on Windows and tested on a subset: deadlocks,
  the large object heap and Windows Forms and WPF UI threads. Some rules do not
  apply to it; the [rule pages](docs/rules/README.md) say which.
- **Other .NET versions** are not in the corpus. DumpMiner reads runtimes
  through [ClrMD](https://github.com/microsoft/clrmd), which may open them, but
  results there are untested.

Limits worth knowing before you start:

- **A dump opens on the system it was taken on, and a Linux dump on Windows too.**
  DumpMiner reads the runtime in a dump with that runtime's data access component
  (DAC), built for the system DumpMiner runs on. It finds the DAC on the machine or
  downloads it from Microsoft's symbol server, with no setup in most cases
  ([Opening dumps](docs/dump-access.md)).
- **Architecture.** The installers are x64 for Windows and Linux and Apple silicon
  for macOS; the Linux builds need glibc, so not Alpine. A dump of a process of
  another architecture, such as a 32-bit one, usually needs a DumpMiner built for
  that architecture. DumpMiner on Windows opens dumps from Alpine and from Arm64
  Linux too.
- **Take dumps with the heap.** A mini or triage dump holds thread stacks but no
  objects: enough for a crash, not for a hang or a memory problem. Rules that
  need objects then report *inconclusive*, never *ruled out*, and the heap views
  have nothing to show.
- **Native code on macOS.** Native frames are unwound, and a crash in native
  code is explained from the registers of the code that faulted, in x64 dumps of
  Windows and Linux processes; machine code is disassembled for x64 and x86.
  Dumps of Apple silicon Macs show none of these yet, and as a macOS core
  records no crash, a crash in native code there is not found. What was null at a
  crash is named far less often in them
  ([what was null or zero](docs/analysis-report.md#what-was-null-or-zero)).
- **Not yet.** `.gcdump` files, and WinDbg and LLDB extensions, are on the
  [roadmap](docs/roadmap.md).

## For AI agents

DumpMiner treats agents as first-class users:

- **MCP server.** `dumpminer mcp` serves 40 tools over standard input and
  output, and 4 more when it may write files or run code from a dump: open a
  dump, analyze it, read each finding's evidence, query the heap by the values
  of fields, and explore threads, locks,
  objects, roots, code, modules, memory and dump comparisons
  ([tools and setup](docs/mcp.md)). In Claude Code:

  ```shell
  claude mcp add --transport stdio dumpminer -- dumpminer mcp
  ```

  Other clients take the same command in their JSON configuration:
  `{ "command": "dumpminer", "args": ["mcp"] }`.
- **Privacy by default.** Results leave out file paths, exception messages and
  object contents unless the person who starts the server allows them. No tool
  writes files, other than downloads into the symbol cache, or runs code from a
  dump unless that person starts the server with the option that allows it.
- **Contracts.** Every result is JSON with a `schemaVersion` and a published
  [JSON Schema](schemas); errors carry a stable code. The formats start at
  version 1.0 with DumpMiner 2.0, and each minor version only adds to them
  ([ADR 0015](docs/adr/0015-contract-1-0.md)). Paged results give their
  total and a cursor for the next page, and most results suggest the calls that
  usually come next. Without MCP, every reporting command of the command-line
  tool writes the same JSON with `--json`.
- **Instructions.** [AGENTS.md](AGENTS.md) tells an agent how to diagnose a dump
  and how to work on this repository, and the [`dumpminer` skill](skills/dumpminer/SKILL.md)
  describes the workflow.

## Privacy and security

Dumps hold secrets and personal data, and they are untrusted input.

- DumpMiner never uploads a dump. It downloads only what it needs to read one:
  the runtime's DAC, and the runtime's own files that a dump lacks, such as its
  modules and the symbols that name their functions, requested by file name and
  build identity, so your program's module names never leave the machine. With
  `--offline` it uses only the machine and its cache
  ([what it sends](docs/privacy.md)).
- Downloaded files are verified before they enter the cache and every time they
  are used ([ADR 0013](docs/adr/0013-download-dacs-into-a-verified-cache.md)).
- The app and the MCP server read each dump in an engine process of its own, and
  so does `analyze`: a damaged dump that crashes or hangs the runtime's reader
  ends only that process.
- AI help sends the report and the results of the tools the model calls, never
  the dump. For a hosted model, exception messages, file paths and object contents
  stay out unless you include them, and the app shows exactly what the first
  question will send before it sends anything.

Never attach a dump to an issue or a pull request. Report vulnerabilities as
[SECURITY.md](SECURITY.md) describes.

## How accuracy is measured

Claims about accuracy need a ground truth. The
[corpus generator](corpus/README.md) runs small programs that each produce one
known problem, or a trap built to look like one, dumps them, and labels each dump
with the findings a correct analysis must report. `dumpminer eval` scores the
rules against those labels, with precision, recall and their confidence
intervals. On every change to the engine, CI generates the corpus on Linux,
Windows and macOS and fails when a rule misses a labelled finding or reports one
that no label allows; it also checks that the MCP server and the desktop app
report what the command-line tool reports on every dump.
`dumpminer eval-investigate` scores a model's investigations the same way,
including with the rules of each case's problem held out
([details](docs/investigate.md#measuring-investigations)).

The corpus shows that the rules find the forms of a problem they were written
for, not how many others there are. That was measured for 2.3.0 on programs that
no rule was developed on, and the rules missed 26 of 68 problems: see
[what the rules miss](docs/rules/README.md#what-the-rules-miss).

## Documentation

| | |
|---|---|
| [Installing DumpMiner](docs/install.md) | Each download, how to check it, and the first start on each system. |
| [Command-line tool](docs/cli.md) | Every command, option, exit code and output format. |
| [Analysis rules](docs/rules/README.md) | What each rule detects, what to do, and when it can be wrong. |
| [The analysis report](docs/analysis-report.md) | The JSON format every front end reads, and its versioning rules. |
| [Serving AI agents over MCP](docs/mcp.md) | Setup, tools, results and privacy options. |
| [Explanations](docs/ai.md) and [investigations](docs/investigate.md) by a language model | Providers, what is sent, how statements are checked. |
| [The desktop app](docs/desktop.md) | What it shows, its processes, installers and updates. |
| [Opening dumps](docs/dump-access.md) | DAC lookup, symbol servers, offline use, errors. |
| [Memory](docs/memory.md), [retained size](docs/retained-report.md), [what if](docs/whatif-report.md), [comparing dumps](docs/diff.md) | Where memory goes and what keeps it. |
| [Extracting modules](docs/modules.md) | A dump's modules written back as files, and what each file says about itself. |
| [Privacy](docs/privacy.md) | When DumpMiner uses the network, what it sends, and what it keeps on the machine. |
| [Troubleshooting](docs/troubleshooting.md) | When the app does not start or a dump does not open, the app's log, and what to put in a report. |
| [Roadmap](docs/roadmap.md) and [decisions](docs/adr/README.md) | What comes next, and why things are the way they are. |

## Building from source

Requirements: the .NET SDK pinned in [`global.json`](global.json) (.NET 11).

```shell
dotnet build
dotnet test
dotnet run --project src/DumpMiner.Cli -- analyze path/to/app.dmp
```

Tests that need dumps read a corpus that you generate as
[corpus/README.md](corpus/README.md) describes. The desktop app also needs
Node.js 22 and Rust; [The desktop app](docs/desktop.md#building-and-running-the-app)
describes how to run it and build its installers.

## Contributing

Contributions are welcome: read [CONTRIBUTING.md](CONTRIBUTING.md) first.
Commits are signed off under the Developer Certificate of Origin. This project
follows a [code of conduct](CODE_OF_CONDUCT.md).

## License

DumpMiner 2.0 is licensed under the [Apache License 2.0](LICENSE); see also
[NOTICE](NOTICE) and [third-party notices](THIRD-PARTY-NOTICES.md). Versions up to
and including 1.x were released under the MIT License. The DumpMiner name is
covered by the [trademark policy](TRADEMARKS.md).
