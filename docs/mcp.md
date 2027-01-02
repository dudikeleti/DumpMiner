# Serving AI agents over MCP

`dumpminer mcp` serves DumpMiner to AI agents and assistants over the
[Model Context Protocol](https://modelcontextprotocol.io), on standard input and
output. An agent opens a dump, runs the same rules as `dumpminer analyze`, and reads
the evidence behind each finding, as structured JSON that it can cite.

Each tool calls the same engine code as the matching command-line command, so an
agent gets the findings a person gets from `analyze --json`. CI checks that on every
dump of the labelled corpus, on Windows, Linux and macOS.

## Setting up

Install DumpMiner first: the desktop app, a command-line archive or the .NET
tool ([Installing DumpMiner](install.md)). A client starts the server as a
command with the argument `mcp`, followed by any of the server's
[options](#options). The command depends on how DumpMiner was installed:

| Installed as | Command |
|---|---|
| The .NET tool | `dumpminer`; on Windows, `cmd` with `/c dumpminer` before the server's arguments (see below) |
| A command-line archive | `dumpminer` once its folder is on `PATH`; otherwise the full path of `dumpminer` (`dumpminer.exe` on Windows) in the extracted folder |
| The desktop app, on Windows | `%LOCALAPPDATA%\DumpMiner\host\dumpminer.exe` |
| The desktop app, on macOS | `/Applications/DumpMiner.app/Contents/Resources/host/dumpminer` |
| The desktop app, on Linux | `/usr/lib/DumpMiner/host/dumpminer` |
| Not installed, with the .NET SDK 10 or later | `dnx` with `--verbosity quiet dumpminer --yes --` before the server's arguments, which downloads the .NET tool's latest release and runs it; on Windows, `cmd` with `/c dnx --verbosity quiet dumpminer --yes --`. Without `--verbosity quiet`, `dnx` can write a line of its own to the output the server answers on, as on macOS when it downloads the tool |

The examples below use `dumpminer`; put your command in its place.

- A client that runs as a desktop app may not see the `PATH` of your terminal.
  If it cannot start `dumpminer`, give it the full path. The .NET tool's is
  `/Users/<you>/.dotnet/tools/dumpminer` on macOS and
  `/home/<you>/.dotnet/tools/dumpminer` on Linux. On Windows it is
  `C:\Users\<you>\.dotnet\tools\dumpminer.cmd`, which goes after `/c` in
  `cmd`'s arguments (next point).
- On Windows, the .NET tool's `dumpminer` is a batch file, `dumpminer.cmd`, and
  a client that starts a server without a shell cannot start a batch file
  itself. Give such a client the command `cmd` with the arguments
  `/c dumpminer mcp`, as in
  `claude mcp add --transport stdio dumpminer -- cmd /c dumpminer mcp`. The
  archive's and the app's `dumpminer.exe` need no `cmd`.
- In a JSON file, write a Windows path in full, with each backslash doubled:
  `"C:\\Users\\<you>\\AppData\\Local\\DumpMiner\\host\\dumpminer.exe"`.
- The desktop app's `dumpminer` is updated with the app. On macOS, open the app
  once before a client starts its `dumpminer`, so that macOS has allowed it
  ([The app on macOS](install.md#the-app-on-macos)).

The [MCP Registry](https://registry.modelcontextprotocol.io) lists the server as
`io.github.dudikeleti/dumpminer`, from version 2.2 on. A client that adds servers
from the registry, or from the package's page on
[nuget.org](https://www.nuget.org/packages/dumpminer), starts it with `dnx`, at the
version it found there.

The server speaks MCP 2026-07-28 and the earlier versions that start with an
`initialize` handshake, so current and older clients both work.

### Claude Code

```shell
claude mcp add --transport stdio dumpminer -- dumpminer mcp
```

Everything after `--` is the command that starts the server, so the server's
options go there too:

```shell
claude mcp add --transport stdio dumpminer -- dumpminer mcp --allow-reproduce
```

With the desktop app on Windows, in PowerShell:

```powershell
claude mcp add --transport stdio dumpminer -- "$env:LOCALAPPDATA\DumpMiner\host\dumpminer.exe" mcp
```

`--scope` says who gets the server: `local`, the default, adds it for you in the
current project; `user` for you in every project; `project` for everyone who
works on the project. `project` keeps the server in `.mcp.json` at the
project's root, to commit with it, in an entry such as:

```json
{
  "mcpServers": {
    "dumpminer": { "type": "stdio", "command": "dumpminer", "args": ["mcp"] }
  }
}
```

Claude Code asks you before it starts the servers of a project's `.mcp.json`.
`claude mcp get dumpminer`, or `/mcp` in a session, shows whether the server
started. `MCP_TIMEOUT` sets how long Claude Code waits for a server to start, in
milliseconds, as in `MCP_TIMEOUT=60000 claude`. For calls that take long, see
[Long calls](#long-calls).

### Claude Desktop

1. Open Claude Desktop's configuration file: choose "Settings" from the Claude
   menu, then "Developer" > "Edit Config", or open the file yourself:
   - macOS: `~/Library/Application Support/Claude/claude_desktop_config.json`
   - Windows: `%APPDATA%\Claude\claude_desktop_config.json`
2. Add DumpMiner under `mcpServers`, next to any servers already there. Give the
   full path of `dumpminer`. On macOS, with the .NET tool:

   ```json
   {
     "mcpServers": {
       "dumpminer": { "command": "/Users/<you>/.dotnet/tools/dumpminer", "args": ["mcp"] }
     }
   }
   ```

   On Windows, with the .NET tool, which `cmd` starts:

   ```json
   {
     "mcpServers": {
       "dumpminer": {
         "command": "cmd",
         "args": ["/c", "C:\\Users\\<you>\\.dotnet\\tools\\dumpminer.cmd", "mcp"]
       }
     }
   }
   ```

   On Windows, with the desktop app:

   ```json
   {
     "mcpServers": {
       "dumpminer": {
         "command": "C:\\Users\\<you>\\AppData\\Local\\DumpMiner\\host\\dumpminer.exe",
         "args": ["mcp"]
       }
     }
   }
   ```

3. Save the file, quit Claude Desktop completely, not only its window, and start
   it again. It reads the file only when it starts.

### VS Code

GitHub Copilot in VS Code reads servers from two kinds of file, each with its own
top-level key.

The Copilot files, which VS Code's Copilot sessions read: `.mcp.json` at the root
of the workspace, to share with everyone who works on it, or
`~/.copilot/mcp-config.json` (`$COPILOT_HOME/mcp-config.json` when `COPILOT_HOME`
is set) for every workspace. Their key is `mcpServers`:

```json
{
  "mcpServers": {
    "dumpminer": { "type": "stdio", "command": "dumpminer", "args": ["mcp"], "tools": ["*"] }
  }
}
```

`"tools": ["*"]` offers all of DumpMiner's tools. To write the entry from VS Code
instead, run "MCP: Add Server" from the Command Palette, choose "Command
(stdio)", enter `dumpminer mcp`, and choose where to keep it: "Global", then
"Copilot Global", for every workspace, or the workspace's `.mcp.json`.

The editor's own files: `.vscode/mcp.json` in the workspace, or `mcp.json` in your
user profile. They serve VS Code's Local harness, which VS Code has deprecated and
will remove in February 2027. Their key is `servers`:

```json
{
  "servers": {
    "dumpminer": { "type": "stdio", "command": "dumpminer", "args": ["mcp"] }
  }
}
```

`code --add-mcp` adds such an entry to your user profile from a terminal:

```shell
code --add-mcp '{"name":"dumpminer","type":"stdio","command":"dumpminer","args":["mcp"]}'
```

VS Code may ask you to trust the server before it starts it.

### Grok Build (formerly Cursor)

Grok Build, the editor formerly named Cursor, still reads `~/.cursor/mcp.json` for
every project and `.cursor/mcp.json` for one project. Their key is `mcpServers`:

```json
{
  "mcpServers": {
    "dumpminer": { "type": "stdio", "command": "dumpminer", "args": ["mcp"] }
  }
}
```

### Long calls

Calls that walk the heap of a large dump, such as the first `analyze_dump`,
`get_retained` or `diff_dumps` on it, can take many minutes. The server stops a
call after `--call-time-limit` seconds ([Options](#options) gives the default):
an analysis then returns the rules that finished, and any other call fails with
`time-limit`. To give calls more time, raise the limit in the server's
arguments, such as `dumpminer mcp --call-time-limit 3600`.

A client has limits of its own:

- Claude Code fails a call after `MCP_TOOL_TIMEOUT` milliseconds, about 28 hours
  when it is not set, and a call to a server that sends nothing for 30 minutes,
  neither a result nor progress (`CLAUDE_CODE_MCP_TOOL_IDLE_TIMEOUT`, in
  milliseconds; `0` turns it off). `analyze_dump` reports progress after each
  rule when the client asks for it; the other tools send nothing until they
  finish. So with a `--call-time-limit` above 1800, also give the server a
  `timeout` in milliseconds, which raises both limits for it, a little above
  the server's own limit:

  ```shell
  claude mcp add-json dumpminer '{"type":"stdio","command":"dumpminer","args":["mcp","--call-time-limit","3600"],"timeout":3700000}'
  ```

  or add `"timeout": 3700000` to the server's entry in `.mcp.json`. A call that
  runs longer than two minutes goes on as a background task while Claude Code
  keeps working; `/tasks` shows it.
- Claude Desktop, VS Code and Grok Build document no setting for how long a tool call
  may take. If one of them gives up on a long call, run the analysis with the
  command-line tool, whose [`analyze`](cli.md#analyze-dump) has a limit of 30
  minutes by default (`--time-limit`).

## Options

The options are the server's, set by the person who starts it. An agent cannot
change them.

| Option | Meaning |
|---|---|
| `--include-paths` | Keep file paths in results and error reports. By default the dump's, the runtime's and the DAC's paths become file names, and any other absolute path becomes `<path>`, because paths can contain user and machine names. |
| `--include-exception-messages` | Include exception messages and the messages of rules that failed with an error. They are text from the process's memory and can contain personal data or secrets. |
| `--include-object-contents` | Include the text of strings, the elements of arrays of numbers, characters and Booleans and the bytes of an object's layout in `get_object` results, the values and ASCII of `read_memory` results, string literals in `get_method`, `decompile`, `find_usages` and `what_is` results, and string constants and attribute arguments in `get_metadata` results. They are the process's data and can contain passwords, keys and personal data, and any string, an exception's message included, can then be read through `get_object`, whatever `--include-exception-messages` says. |
| `--write-files-to <folder>` | Let tools write files into this folder, which is created when the server starts: `extract_modules` writes a dump's modules, each call into a new folder inside it, and `save_object` and `save_memory` write objects and ranges of memory into a folder for each open dump. Without it no tool writes files, other than downloads into the symbol cache. |
| `--allow-reproduce` | Offer `reproduce_exception`, which runs the program's code from a dump again in a sandbox. Without it, no tool runs code from a dump. |
| `--max-open-dumps <n>` | Most dumps open at once, from 1 to 64. Default: 4. When one more dump has opened, the server closes the one used least recently, preferring one that is not busy, and its handle then fails with `unknown-handle`. |
| `--call-time-limit <seconds>` | Most time a tool call may work on a dump, from 1 to 86400. Default: 1800, as the command line and the desktop app have it. An analysis that runs longer returns the rules that finished and marks the others `cancelled` with `reasonCode` `time-limit`; when the rule that runs does not stop, the server ends the dump's engine 15 seconds after the limit and still returns that report. Any other call that runs longer fails with `time-limit`. |
| `--program <folder>` | Folder with the program's files, for the code that a dump leaves to them, for every dump that `open_dump` opens without a `programFolder` of its own; see [A dump from another computer](dump-access.md#a-dump-from-another-computer). |
| `--no-verify-dac-signature`, `--symbol-server <url>`, `--symbol-cache <dir>`, `--offline` | How the runtime's data access component (DAC), which reads the dump, is found and checked; see [Opening dumps](dump-access.md). |

There is no `--dac` option: a DAC is a native library that the engine loads, so an
agent must not be able to choose one.

## Tools

| Tool | Arguments | Result |
|---|---|---|
| `open_dump` | `path` (absolute, on this machine), `programFolder` (absolute, on this machine: the folder with the program's files, when `programFiles` names files not found) | A handle for the other tools, with the dump's OS, architecture and .NET runtimes, and whether the code of the program's own assemblies can be read, `programFiles` ([schema](../schemas/1.3/mcp-opened-dump.schema.json)). The same path returns the same handle, except with a `programFolder` the dump was not opened with, which opens it again under a new one. |
| `analyze_dump` | `handle`, `rules` (IDs; all when left out), `maxCost` (`stacks` or `heap`, the default) | The verdict, the findings, their links and every rule's outcome, as in the [analysis report](analysis-report.md); the evidence is listed by ID, kind and title only ([schema](../schemas/1.3/mcp-analysis-overview.schema.json)). Of an analysis that would take more than 50,000 characters, such as that of a process with hundreds of threads in exceptions, it gives the most important findings that fit; `findingsLeftOut` and `evidenceLeftOut` say how many more there are, and `get_finding` and `get_evidence` give each by its ID. |
| `get_finding` | `handle`, `findingId`, `maxFrames` | One finding with its rule, the evidence it cites and its links ([schema](../schemas/1.3/mcp-finding-detail.schema.json)). Where all the evidence would take more than 50,000 characters, the first of each kind that fit; `evidenceLeftOut` says how many more there are. |
| `get_evidence` | `handle`, `evidenceIds` (up to 50), `maxFrames` | Evidence items by ID ([schema](../schemas/1.3/mcp-evidence-list.schema.json)). |
| `list_modules` | `handle`, `nameContains`, `image`, `maxItems`, `cursor` | The PE modules of the dumped process, by address, with what the runtime keeps of each assembly as SOS `clrmodules -v` prints it (module and assembly addresses, layout and size), then, on Linux and macOS, the native libraries that are not PE files, with their build ID and, for .NET's own, version ([Native libraries](modules.md#native-libraries)); the pages walk both lists ([schema](../schemas/1.3/mcp-module-list.schema.json)). With `image`, also what the file of each module on the page says about itself: PE and CLI headers, assembly attributes, PDB, signature, imports, exports and version resource ([Extracting modules](modules.md#what-a-modules-file-says-about-itself)); paths are file names unless the server runs with `--include-paths`. |
| `extract_modules` | `handle`, `names` (1 to 20 parts of file names, such as `MyApp.dll`), `maxModules` (default 20, at most 200) | Only when the server runs with `--write-files-to`. Writes the modules whose file name contains one of `names` as files, as `dumpminer modules --extract` does ([Extracting modules](modules.md)), into a new folder inside the `--write-files-to` folder, named after the dump (`app-modules`, then `app-modules-2`, and so on), and never replaces a file ([schema](../schemas/1.3/mcp-extracted-modules.schema.json)). The result names that folder and each file written, by name only unless the server runs with `--include-paths`, with where each file's bytes came from, how many of its pages the dump lacked and its notes. When no module or more than `maxModules` modules match, the call fails with `invalid-arguments` before anything is written. |
| `list_threads` | `handle`, `view` (`groups`, the default, or `table`), `maxItems`, `maxFrames`, `cursor` | The live managed threads, grouped by identical stack, most threads first, as `dumpminer threads --json`; shows what every thread was doing, also where no rule found a problem ([schema](../schemas/1.3/mcp-thread-list.schema.json)). With `view` `table`, one page of the thread table (`threadList`) instead, as SOS's `clrthreads` lists threads: the threads the runtime knows, running or ended, then the OS threads of the dump it has no record of, each with its OS ID, thread object, roles (finalizer, thread pool, timer...), state, GC mode, lock count, apartment and current exception ([`threads`](cli.md#threads-dump)). A thread's `name` is withheld unless the server runs with `--include-object-contents`; its roles stay. |
| `get_stack` | `handle`, `thread` (a managed thread ID, as `list_threads`, `list_locks` and findings give it) or `osThread` (an OS thread ID, `0x1e58` or `7768`, as the thread table, native debuggers and crash reports give it), `maxItems`, `cursor` | One thread's stack, one page of frames at a time, innermost first, as `dumpminer stack --json` ([schema](../schemas/1.3/mcp-stack.schema.json)), with the thread's row of the thread table in `threadDetails` (its `name` withheld as in `list_threads`); an OS thread the runtime has no record of has its row, its native frames only and `threadNote` `no-runtime-thread`. Each frame's method, stack pointer, IL offset, source line, its arguments and local variables with their values where it stands, as SOS's `clrstack -a` reads them, and the objects it keeps alive in its stack slots and registers, as the garbage collector reports them, with the address a reference that points inside an object holds (`interiorAddress`). On x64 Windows and Linux dumps also the native frames between them, each by module, offset and the function there, named by the module's symbol table, debug file or PDB where one is found, else by its exports (`symbolFrom`), with how it was found and, where unwinding stopped, why (`unwindNote`); other platforms have `nativeFramesNote`. `variablesNote` says why a frame's variables, or the stack's, were not read: they are read from dumps of x64 processes. Source files are reduced to their names unless the server runs with `--include-paths`. Portable PDBs are read from where the build wrote them, next to the module, embedded in the module, the symbol cache, and, for a .NET runtime's own modules only and unless the server runs with `--offline`, the symbol servers. A thread of .NET 10 or earlier that is throwing an exception lists no roots, with `rootsNote` `exception-dispatch`, because that runtime crashes while it reports them ([`stack`](cli.md#stack-dump---thread-id)). A thread the dump holds no registers for lists no frames, with `rootsNote` `no-thread-context`, and one whose stack a damaged dump lost at most the native frame at which it stopped, with `stack-not-in-dump`; a thread on which the runtime's walk finds no .NET frame lists no roots, with `rootsNote` `no-frames`. The runtime's walk stops at 4,096 frames, as on a stack that overflowed: `totalIsLowerBound` is then true, and the thread's outermost frames are not listed. A thread that runs no managed code, such as the background GC thread or a finalizer thread that waits for work, lists no roots, with `rootsNote` `no-managed-code`: the garbage collector finds no references on its stack, and a word there that holds an object's address is left from earlier work. |
| `list_locks` | `handle`, `maxItems`, `cursor` | The locks that threads wait for, each with its object, kind, the thread that holds it and the threads blocked acquiring it, and the threads blocked on a lock their stack does not identify, as `dumpminer locks --json` ([schema](../schemas/1.3/mcp-lock-list.schema.json)). Monitors and `System.Threading.Lock` only; a dump without the heap, such as a minidump, gives a `failed` result with `heap-not-in-dump`. Each lock's `state` is the runtime's own: thin lock, sync block or `System.Threading.Lock`, the sync block's index and address, `monitorHeld` as SOS `syncblk` prints it, the recursion, the waiters the runtime counts and the holder's runtime `Thread` object. |
| `list_types` | `handle`, `nameContains`, `minBytes`, `liveness` (`live`, the default, `dead` or `all`), `generation` (`gen0`, `gen1`, `gen2`, `large`, `pinned` or `frozen`; the whole heap when left out), `byMethodTable` (default false), `maxItems`, `cursor` | The types of the live objects, most bytes first, with their object counts and bytes, as `dumpminer types --json` ([schema](../schemas/1.3/mcp-type-list.schema.json)). With `liveness` `dead` or `all`, a `generation` or `byMethodTable`, as SOS `dumpheap -stat` and `dumpgen` count them: the dead objects or all of them (each type with its live and dead objects apart), one part of the heap, or one row for each method table with its module; `allObjects` then counts every object of the heap or part live, dead and as free space. DumpMiner counts an object that only a thread-static field keeps alive as live, which SOS `dumpheap -live` does not ([`types`](cli.md#types-dump)). The first call walks the whole heap, unless `analyze_dump`, `list_objects`, `get_retained`, `diff_dumps`, `find_roots`, `find_referrers` or `what_if` already did; the first with `liveness`, `generation` or `byMethodTable` also walks every segment. |
| `list_objects` | `handle`, `type` (its full name, exactly as `list_types` gives it), `methodTable` (instead of `type`, as `list_types` with `byMethodTable` gives it), `minBytes` (default 0; above 0 when `type` and `methodTable` are left out), `maxBytes` (at least `minBytes`; no limit when left out), `liveness` and `generation` (as `list_types` takes them), `maxItems`, `cursor` | The live objects of one type, or of every type from `minBytes` on, largest first, each with its address, type, size and the part of the heap it is in, as `dumpminer objects --json` ([schema](../schemas/1.3/mcp-object-list.schema.json)): the addresses that `get_object` and `find_roots` take. The objects of a type listed whole are the live objects `list_types` counts, so `page.total` and `bytes` are the type's count and bytes there; a name no live object has lists none. Each object says whether it is `live`. Listing other objects than the last ones listed walks the whole heap again; the pages of one listing reuse that walk. |
| `list_strings` | `handle`, `liveness` (as `list_types` takes it), `minCount` (default 2, at least 1), `maxLength` (default 100, at most 4096), `maxItems`, `cursor` | The strings of the heap by value, the values whose copies beyond the first take the most bytes first, as `dumpminer strings --json` and SOS `dumpheap -strings` count them ([schema](../schemas/1.3/mcp-string-list.schema.json)): each value's length, `hash` (the first 16 bytes of the SHA-256 of its UTF-16 characters, the same for the same text in every dump), how many strings hold it, their bytes, `wastedBytes` (all copies but one) and `example`, the address of the first. The text is withheld unless the server runs with `--include-object-contents`. The first call for a `liveness` walks the whole heap. |
| `list_fields` | `handle`, `type` (its full name, as `list_types` gives it), `path` (a field that references objects, to list the fields of those), `derived` (default true), `nameContains`, `maxItems` (default 100), `cursor` | What `query_heap` can read of the live objects of a type, as `dumpminer fields --json` ([schema](../schemas/1.3/mcp-field-list.schema.json)): one page of the fields by the names a query takes, each with what it holds, its type and, for an enum, its members; the computed values that apply; and, when no object is of the type, types whose names resemble it. |
| `query_heap` | `handle`; `ready` (the name of a ready-made query) and `set` (its parameters, as `items=5000`); or `type`, `derived` (default false), `where` (up to 16 conditions, as `Status = Paid`), `ignoreCase`, `groupBy` (up to 4 fields), `minCount`, `sum`, `orderBy`, `ascending`, `show`, `holders` and `liveness` (as `list_types` takes it); `maxItems`, `cursor` | The objects whose fields have the values asked for, or how many objects have each value, as `dumpminer query --json` ([schema](../schemas/1.3/mcp-heap-query.schema.json)): the query as it was asked, how many objects were looked at and how many match, their types, what holds them when asked, and one page of the objects or groups. It judges nothing. See [Heap queries](heap-queries.md) for the names, the operators and what counts as equal. Text is withheld ([Privacy](#privacy-and-untrusted-data)). |
| `list_sync_blocks` | `handle`, `heldOnly` (default false), `maxItems`, `cursor` | Every entry of the runtime's sync block table, as `dumpminer sync-blocks --json` and SOS `syncblk -all` ([schema](../schemas/1.3/mcp-sync-block-list.schema.json)): its index, `SyncBlock` address, object, `monitorHeld` as SOS prints it, recursion, waiters, the thread that holds the monitor (managed and OS thread IDs and its runtime `Thread` object), the `System.Threading.Lock` behind the monitor on .NET 11, and its COM interop data; free entries included. `heldOnly` lists only the entries whose monitor a thread holds, as `syncblk` without `-all`. A dump without the heap gives a `failed` result with `heap-not-in-dump`. |
| `verify_heap` | `handle`, `maxItems`, `cursor` | The managed heap checked for corruption, as `dumpminer verify-heap --json` and SOS `verifyheap` ([schema](../schemas/1.3/mcp-heap-verification.schema.json)): how many objects (free space included), segments and sync block entries were checked, and one page of the corruptions, each with its object, type, kind, offset and value, part of the heap, segment and, for the sync block table, the index in the header and in the table. The first call walks the whole heap. |
| `get_out_of_memory` | `handle` | For each GC heap, the last allocation it could not make room for, as `dumpminer out-of-memory --json` and SOS `analyzeoom` ([schema](../schemas/1.3/mcp-out-of-memory.schema.json)): the reason, what the garbage collector failed to get, whether it was for the large object heap (null when the runtime did not record it), the size asked for, the commit space available and the collection it happened in; none when no heap recorded one. |
| `list_handles` | `handle`, `kinds` (`strong`, `pinned`, `async-pinned`, `weak-short`, `weak-long`, `dependent`, `ref-counted`, `sized-ref`, `weak-win-rt`, `weak-interior-pointer`, `cross-reference`; all when left out), `type`, `maxItems`, `cursor` | The GC handles, every one counted by kind, and one page of them with each handle's kind, object and its size, the dependent object of a dependent handle and the count of a reference-counted one, as `dumpminer handles --json` ([schema](../schemas/1.3/mcp-handle-list.schema.json)). A dump without the heap gives a `failed` result with `heap-not-in-dump`. |
| `get_finalizer_queue` | `handle`, `list` (`types`, the default, or `objects`), `readyOnly`, `type` (with `objects`), `maxItems`, `cursor` | The objects whose finalizers are still to run, as `dumpminer finalizer --json` ([schema](../schemas/1.3/mcp-finalizer-queue.schema.json)): how many are queued for the finalizer thread and how many only registered, the finalizer thread, and one page of their types or of the objects, queued ones first. |
| `get_runtime` | `handle`, `type` (method table or full name; leave it out for the domains), `maxItems` (slots, default 20, at most 200), `cursor` | What the runtime keeps of the code it loaded, as `dumpminer runtime --json` ([schema](../schemas/1.3/mcp-runtime-view.schema.json)): without `type`, the application domains with their loader allocators and loader heaps, and the JIT compiler's code heaps, each heap with its kind, start, size and the bytes the dump holds; with `type`, its method table's parent, module, sizes, counts, EEClass or canonical method table, interface map, static fields with their values in each domain, thread-static fields with their values on each thread, and its slots paged, each with its entry point, method descriptor, method and how it was compiled. |
| `what_is` | `handle`, `value` (an address `0x…`, a metadata token `0x…` of any table, or `App.dll!0x0a000012`) | What the value is in the dump, as `dumpminer whatis --json` ([schema](../schemas/1.3/mcp-whatis-view.schema.json)): the object at it or the object, field or element it is inside, free heap space, a method table, a method descriptor, native code with the offset into it, a module's image, the runtime's record of a module, domain or thread, a thread's stack, a GC handle or a loader heap, the most specific first; and for a token what its row holds in each module that has it, the program's own first: a definition, a reference with its definition through any type forwarders, a generic instantiation, a local variables' or call site's signature decoded with its bytes, a string literal (withheld unless the server runs with `--include-object-contents`), a parameter, property, event, module or assembly reference, or an exported type. `next` calls read more of the first meanings. |
| `read_memory` | `handle`, `address`, `length` (1 to 65536 bytes, default 128), `unit` (`bytes`, the default, `words`, `dwords`, `qwords` or `pointers`), `maxItems` (rows), `cursor` | A range of the dump's memory, as `dumpminer read --json` ([schema](../schemas/1.3/mcp-memory-read-view.schema.json); see [`read`](cli.md#read-dump-address)), with its rows paged: what the first address is, each row's values and ASCII, or one pointer a row, each pointer that something of the dump is at named as `what_is` names it, and the bytes the dump does not hold with why, as `null`, never as zeros. The values and ASCII are the process's data, withheld (as `<withheld>`, and the ASCII as `null`) unless the server runs with `--include-object-contents`, but for the pointers that something of the dump is at; `redactions.objectContents` counts the rows withheld. `next` reads the next rows, or the bytes after the range. |
| `list_segments` | `handle`, `maxItems`, `cursor` | The garbage collector's mode, its heaps, the segments or regions added up by kind, and one page of them with each one's heap, kind, object range and allocated, committed and reserved bytes, as `dumpminer segments --json` ([schema](../schemas/1.3/mcp-segment-list.schema.json)). |
| `list_exceptions` | `handle`, `type`, `liveOnly`, `maxItems`, `cursor` | The exception objects on the heap, every one counted by type, and one page of them: those threads are throwing first, then live ones, then garbage, each with its type, HRESULT, thread, throw site, frame count and inner exception, as `dumpminer exceptions --json` ([schema](../schemas/1.3/mcp-exception-list.schema.json)). Messages are withheld unless the server runs with `--include-exception-messages`. The first call walks the whole heap. |
| `get_threadpool` | `handle`, `queue`, `callback`, `maxItems`, `cursor` | The thread pool, as SOS's `threadpool -wi` prints it: the runtime's counters, the pool's threads with their roles, its queues, every queued work item grouped by the method it will run, and one page of the items with their address, type, queue, method, delegate, target and state, as `dumpminer threadpool --json` ([schema](../schemas/1.3/mcp-threadpool-view.schema.json)). |
| `list_timers` | `handle`, `kind`, `callback`, `maxItems`, `cursor` | The timers not yet disposed, as SOS's `timerinfo` prints them, grouped by kind and method, and one page of them with their queue, due time, period, method, target, state and, for a `System.Timers.Timer`, its `Elapsed` handlers, as `dumpminer timers --json` ([schema](../schemas/1.3/mcp-timer-list.schema.json)). |
| `list_async` | `handle`, `method`, `address`, `includeTaskOnlyChains`, `garbageOnly`, `wait`, `maxItems`, `maxFrames`, `cursor` | The chains of async calls, as SOS's `dumpasync` prints them, the longest first, each with its first `maxFrames` frames: state machine and state, or the method that .NET 11's runtime async suspended, awaiter, task status and flags, liveness, and the threads that block on a task; and every async method with calls in progress counted by state and by whether its calls can still go on (`hung`, `unheld-lock`, `unread-channel`, `only-static-fields`, `not-checked`, `can-end`, by the checks of DM0010; see [`async`](cli.md#async-dump)), with what each chain waits for and the root that can still complete it, as `dumpminer async --json` ([schema](../schemas/1.3/mcp-async-list.schema.json)). `wait` lists only chains with calls of one verdict; when calls may wait forever, `next` offers the gravest. The first call walks the whole heap. |
| `reproduce_exception` | `handle`, `thread` (a managed thread ID; the crash's thread by default), `frame` (only this frame, by its position in the exception's stack trace), `program` and `fixed` (full paths of folders with builds of the program), `timeLimitSeconds` (default 20, at most 300) | Only when the server runs with `--allow-reproduce`. Runs the program's own frames of the exception again in a sandbox, each with the arguments, objects and static fields the dump holds, and tells whether one throws the dump's exception again, and with `fixed` whether the fixed build still does, as `dumpminer reproduce --json` ([schema](../schemas/1.3/mcp-reproduction.schema.json); see [`reproduce`](cli.md#reproduce-dump) for what runs, what is guessed in optimized code and the sandbox). Exception messages, and what a rerun wrote, are withheld unless the server runs with `--include-exception-messages`; assembly paths become file names unless it runs with `--include-paths`. Each rerun can take up to `timeLimitSeconds`, so a call can take minutes, within `--call-time-limit`. |
| `get_object` | `handle`, `address`, `maxItems`, `maxTextLength` (default 1024, at most 65536), `maxFrames` (default 30, at most 200), `retained` (default false), `cursor` | One object of the heap by the address where it starts, as findings, paths, `list_objects` and other objects' fields give it: its type, size and generation, its method table, module and type token, its decoded header (hash code, sync block, suppressed finalizer, the thread that holds its monitor), and its fields with their offsets, tokens, values and the objects they reference, one page of an array's elements or of the methods a delegate calls (each with its method, whether it is static, and its target: the object it calls the method on, or the object it binds a static method to as its first argument; a method that is not named with why, and the DynamicMethod or native function it calls), a struct field that is not listed as its fields with why, or a string's length and text, and its `layout`: where each part of the object lies in memory, from the header word in front of it (header, method table pointer, each field, padding, an array's length and elements, a string's characters), as `dumpminer object --json` ([schema](../schemas/1.3/mcp-object-view.schema.json)); an exception object also has its exception, with at most `maxFrames` frames of each stack. With `retained`, what the object keeps alive and the object or root that keeps it alive, as `dumpminer object --retained`; the first such call on a dump computes the heap's dominator tree, which the server keeps until the dump closes. String text, the elements of arrays of numbers, characters and Booleans and the layout's `bytes` are withheld unless the server runs with `--include-object-contents`, and exception messages unless it runs with `--include-exception-messages`. |
| `compare_objects` | `handle`, `left`, `right` (addresses, as for `get_object`), `maxItems`, `cursor` | Two objects of the heap compared, as `dumpminer compare-objects --json` ([schema](../schemas/1.3/mcp-object-comparison.schema.json)): whether they have the same type, what was compared, whether it is equal, and how many fields, elements or characters differ or could not be compared. Two objects compare by their fields, matched by name and side by side with whether each holds the same bytes (a reference when it is to the same object); two arrays of one type, or of references, by every element, with one page of the elements that differ; two strings by their characters, with their lengths and the index where they first differ, never their text. Objects of other kinds give `compared: none`. The values of the differing elements of arrays of numbers, characters and Booleans are withheld unless the server runs with `--include-object-contents`; their indexes and counts stay. |
| `save_object` | `handle`, `address`, `raw` (default false) | Only when the server runs with `--write-files-to`. Writes the object to a new file, as `dumpminer object --save` does: a string's text as UTF-8, an array of numbers, characters or Booleans as its elements, any other object, or any object with `raw`, as the heap stores it ([schema](../schemas/1.3/mcp-saved-object.schema.json)). The file goes into a folder for the dump (`app-objects`, then `app-objects-2` for another open dump of the same name) and is named after the object's address and type, such as `0x7f3a2c4e1000-Byte.bin`, with `-2` and so on when that name is taken. Strings and those arrays hold the process's data, so they are saved only when the server also runs with `--include-object-contents`; otherwise the call fails with `invalid-arguments` and writes nothing. The result names the file by name only unless the server runs with `--include-paths`. |
| `save_memory` | `handle`, `address`, `length` (1 to 65536 bytes), `fillUnreadable` (default false) | Only when the server runs with `--write-files-to`, and only when it also runs with `--include-object-contents`, since the bytes are the process's data; otherwise the call fails with `invalid-arguments` and writes nothing. Writes the range to a new file, exactly as the process held it, as `dumpminer read --save` does ([schema](../schemas/1.3/mcp-saved-memory.schema.json)), in the dump's folder that `save_object` uses, named after the address and length, such as `0x7f3a2c4e1000-256-bytes.bin`, with `-2` and so on when that name is taken. A range the dump does not hold whole fails with `invalid-arguments` and writes nothing, unless `fillUnreadable` writes zeros for the missing bytes, which `filledBytes` counts. The result names the file by name only unless the server runs with `--include-paths`. |
| `get_method` | `handle`, `address`, `list` (`il`, the default, `module-il`, or `native`), `maxItems` (instructions; default 200, at most 1000), `cursor` | One method by its method descriptor (`methodDesc` of a method reference) or any address in its native code, such as a frame's `instructionPointer` from `list_threads` or evidence: how it was compiled, where its native code is (with `codeNote` when that is unknown or a frame runs an earlier version), and which native code each IL offset became, with either its IL as IL assembly writes it, its exception clauses and local variables, or with `list` `native` its x64 or x86 instructions and the method or JIT helper each call reaches, and what the runtime records of the native code (its header, every version with its tier, and the exception clauses as compiled), as `dumpminer method --json` ([schema](../schemas/1.3/mcp-method-view.schema.json)), with the instructions paged. The IL is the IL the runtime compiles: a body a profiler gave the method, or a ReJIT version, is read from the dump and `il.origin` says so; `list` `module-il` pages the IL the module defines instead. `ilCheck` checks the IL as the runtime would and lists each problem with what the runtime does with it (see `dumpminer method`). String literals (`ldstr`) are withheld unless the server runs with `--include-object-contents`. |
| `decompile` | `handle`, `target`, `maxLines` (default 400, at most 2000), `cursor` | The C# of one method, by its method descriptor or any address in its native code, or of one type, by its full name (`Namespace.Type`, `Outer+Inner` for a nested type, ``List`1`` for a generic one) optionally after its module's file name and `!`, or of either by its metadata token after its module's file name and `!` (`App.dll!0x06000123` for a method, `App.dll!0x02000011` for a type), as `dumpminer decompile --json` ([schema](../schemas/1.3/mcp-decompile-view.schema.json)), with the lines paged: for a method, the lines of the page each range of its IL became, so that a frame's `ilOffset` from `get_stack` finds the line its thread is on; where the module's image came from, the decompiler and its version, and which referenced assemblies were read on this machine, with their versions, why the module needs each and the types each forwards, or are missing. A module, which decompiles into a project of files, is refused: this server writes no files, and `dumpminer decompile <dump> App.dll --project <folder>` does it. String literals are withheld unless the server runs with `--include-object-contents`. |
| `get_metadata` | `handle`, `target`, `name` (modules only), `maxItems` (default 20, at most 200), `cursor` | What a module's metadata defines and references, by its file name, or one type's members, by its full name or `Module.dll!0x02…` token, as `dumpminer metadata --json` ([schema](../schemas/1.3/mcp-metadata-view.schema.json)): for a module, its identity and assembly attributes, the assemblies it references and whether the process had loaded them, and its types paged, with the method table the runtime made for each; for a type, its declaration, attributes and layout, and its fields, methods, properties, events and nested types paged together in that order, each with its token and C# declaration, and for a method its RVA, method descriptor and whether it was compiled. `name` keeps the types whose full name contains it. String constants and string attribute arguments are withheld unless the server runs with `--include-object-contents`. |
| `find_usages` | `handle`, `target`, `maxItems` (places of each kind; default 20, at most 200), `cursor` | The code that sets a field and what it stores, the code that makes an object and leaves the field without a value, and the code that uses the value, or what a method returns, without a check for null or zero in the same method, each with its method, its expression and its source line, as `dumpminer usages --json` ([schema](../schemas/1.3/mcp-usage-view.schema.json)). `target` is a field, a property or a method by name (`Shop.Order.Customer`, optionally after `App.dll!`), a field or a method by its token (`App.dll!0x04000012`), or a method by its method descriptor or an address in its native code. The lists are paged together, and `page` counts the longest. It reads the code, so it works without a heap, and says what the code does and not what the program did; methods with too many ways through them (`notFollowed`) and modules whose code is not there (`modulesNotRead`) are listed. String literals in the expressions are withheld unless the server runs with `--include-object-contents`. |
| `find_roots` | `handle`, `address`, `maxItems` (default 10), `maxSteps` (default 30, at most 200), `cursor` | Why the object at the address is alive: each root that reaches it, nearest first, with a shortest chain of references from the root and the chain's `signature`, computed like the signature of a finding's object path, as `dumpminer roots --json` ([schema](../schemas/1.3/mcp-root-path-view.schema.json)). A thread's stack counts as one root; it names its `thread` and lists in `stackSlots` each stack slot or register of the thread's frames that holds a reference leading to the object, with the frame's index as `get_stack` numbers it, its method, stack pointer, the slot (`rbp-0x30`) or register, and the chain's length, as SOS's `gcroot` lists them, and in `unreportedFrames` the frames the runtime reports nothing of, as the dump lacks their GC information, any of which may hold it ([`roots`](cli.md#roots-dump-address)). `live` false means no root reaches it: the object is garbage, unless it is in a frozen segment. The first call builds the heap's reference graph, unless `analyze_dump`, `get_retained`, `diff_dumps` or `what_if` already did. |
| `find_referrers` | `handle`, `address`, `type`, `maxItems` (default 50), `cursor` | What references the object at the address, one step back: the `roots` that reference it directly, and the live objects that do, counted by type in `byType` (most first) and listed in that order, each with how it holds the object (`kind` `field`, `element` with `index`, or `dependent-handle`; `field`; `slots`), as `dumpminer referrers --json` ([schema](../schemas/1.3/mcp-referrer-view.schema.json)). `type` lists only the referrers of that type. Only references between live objects are indexed: an object that is not `live` has no referrers listed. It shares the reference graph of `find_roots`. |
| `get_memory` | `handle`, `freeSpace` (default true) | Where the process's memory goes, as `dumpminer memory --json` ([schema](../schemas/1.3/mcp-memory-view.schema.json)): the totals, the operating system's counters as the dump recorded them, and the categories, largest first, each byte counted in one only: the managed heap by generation, the runtime's own heaps, thread stacks, images, mapped files, and native memory that none of these accounts for, with `nativeShare`, its share of the private memory as DM0200 gives it (see [Memory composition](memory.md)). A dump that does not describe all of the process's memory, such as a minidump written without the heap, gives a `partial` result whose unknown sizes are null. `freeSpace` false skips the walk of the heap that measures the free space between objects. Each call measures again. |
| `get_retained` | `handle`, `list` (`owners`, the default, or `roots`), `minBytes` (default 1 MiB), `maxItems`, `cursor` | What keeps the live objects alive, largest first, as `dumpminer retained --json` ([schema](../schemas/1.3/mcp-retained-view.schema.json)): the owners, each a root and the chain of types by which it holds objects, with the bytes it retains, its own bytes and objects, and a `signature` that is the same for the same ownership in another dump of the same program; or the roots and the bytes each alone retains. Owners nest: an owner's bytes include those of the owners below it, and `parent` names the owner one step up. The first call builds the heap's reference graph and its dominator tree, unless `diff_dumps` with `owners` already did and the call asks for a `minBytes` of at least 1 MiB. |
| `what_if` | `handle`, `cuts` (1 to 16 of `owner:<signature>`, `root:<name>` or `field:<Type>.<field>`, where an owner's chain gives a step's `field` and the `type` of the step before it), `minBytes` (default 1 MiB), `maxItems` (default 20, at most 200) | The heap as if those references were gone, as `dumpminer whatif --json` ([schema](../schemas/1.3/mcp-whatif-view.schema.json)): how many references each cut matched, the live heap before and after, the objects and bytes the garbage collector would free with the types that free the most, and the owners that keep the rest alive, in one `owners` object with its `total` (where `get_retained` has an `owners` array and a `page`). A cut that matches nothing is `invalid-arguments`. Each call computes the dominators of the heap without the cuts, from the reference graph the handle keeps. |
| `diff_dumps` | `handles` (2 or more open dumps of one process, in the order they were written: at most 8, and no more than `--max-open-dumps`), `list` (`types`, the default, or `owners`), `owners` (default true), `minBytes` (default 1 MiB), `minCount` (default 1000), `maxItems`, `cursor` | How the live objects changed from each dump to the next, as `dumpminer diff --json` ([schema](../schemas/1.3/mcp-diff-view.schema.json)): a verdict, each dump's live heap or why it was not compared, and the types or owners whose objects changed, growing ones first, with their counts and bytes in every dump. A type or owner grows when it gains, in every interval, its share of `minBytes` or `minCount`. A dump without a whole heap, such as a minidump, is not compared, and the exception message of a failed heap walk is withheld unless the server runs with `--include-exception-messages`. Each dump's engine counts its heap once, with owners when asked, and the server compares the counts; the handles must still be open, so the server's `--max-open-dumps` (default 4) caps how many dumps one call compares, and more handles than that is `invalid-arguments`. |
| `list_queries` | none | The ready-made heap queries with what can be set in each, and the operators and computed values that any query can use, as `dumpminer queries --json` ([schema](../schemas/1.3/query-catalog.schema.json)). |
| `list_rules` | none | The rule catalog, as `dumpminer rules --json` ([schema](../schemas/1.3/rule-catalog.schema.json)). |
| `close_dump` | `handle` | Ends the dump's engine process ([schema](../schemas/1.3/mcp-closed-dump.schema.json)). |

When the call carries a progress token, `analyze_dump` sends a progress
notification as each rule completes, with `progress` the rules completed so far,
`total` the rules the analysis reports on, and a message with the rule's ID and
outcome. The notification of the rule that completes the rules of one cost adds
the verdict so far: the rules that read thread stacks end in seconds, so an agent
has a first verdict before the heap rules, which can take minutes on a large
heap, have finished.

`get_finding` and `get_evidence` read the latest `analyze_dump` result of the
handle, and run a full analysis first when there is none. Stacks are cut to
`maxFrames` innermost frames (default 30, at most 200). `list_modules`,
`list_threads`, `get_stack`, `list_locks`, `list_types`, `list_objects`, `list_fields`, `query_heap`, `find_usages`, `list_handles`, `get_finalizer_queue`, `list_segments`, the slots of `get_runtime`,
`list_exceptions`, `get_retained`, `diff_dumps` and the elements of an array or the methods of a delegate in
`get_object` are paged, and so are the elements that differ in `compare_objects` and the roots of `find_roots` and the referrers of `find_referrers`: `maxItems`
(default 20, or 10 for `find_roots`, 50 for `find_referrers` and 100 for `list_fields`, at most 200) and an opaque `cursor`, which
only works with the same query; each page says its `total`, whether it was
`truncated`, and the `nextCursor`. The engine reads a dump's threads and locks, counts its
types, builds its reference graph, measures what is retained and takes its
census for `diff_dumps` once (a census without owners is taken again the first
time owners are asked for), reads its handle table, finalization queues,
segments and exceptions once, and walks the heap once for the type and size
`list_objects` last asked for and for the query `query_heap` last answered, so
their pages are consistent. `analyze_dump`,
`list_types`, `list_objects`, `list_fields`, `query_heap`, `get_retained`,
`diff_dumps`, `find_roots`, `find_referrers` and `what_if` share these walks as the engine's requests do
([Shared walks](engine.md#shared-walks)): the heap is marked and its dominator
tree computed once per handle, so after `analyze_dump` they take seconds even on
a large dump. `get_retained` lists again only for a smaller `minBytes` than any
before on the handle, and keeps every owner and root of at least that size until
the dump closes, so a small `minBytes` on a large dump costs memory. `what_if` is not paged: `maxItems` bounds its freed types
and its owners.

No tool changes the dump. Unless the server runs with `--offline`, the tools that
read a dump can download the runtime's DAC and module images that the dump lacks
into the symbol cache, and `get_stack` the PDBs of the runtime's own modules; nothing else is written. `open_dump` refuses network paths
such as `\\server\share\app.dmp`, because opening one sends the user's credentials
to that server; on Windows it opens only drive paths, such as `C:\dumps\app.dmp`.
The same holds for `programFolder`.

Arguments are checked strictly: an unknown or misspelt argument is an error, never
ignored. Each tool's input schema gives every number's `minimum` and `maximum`,
every list's `minItems` and `maxItems`, and every optional argument's `default`,
and a value outside them fails with `invalid-arguments`, naming the argument and
its bounds. Each tool's output schema is the published schema of its result
without the descriptions of its fields, and with a part that comes again given as a
reference to the first, which keeps the tool list under 300 KB
with every tool offered; its description links the published file, where every
field is described. Every tool is marked read-only and idempotent except
`extract_modules` and `save_object`, which write files, and `reproduce_exception`,
which runs the dumped program's code; none is marked destructive. The tools that
read a dump are marked open-world, because they can download what the dump lacks,
unless the server runs with `--offline`; `reproduce_exception` always is.

A call that the client cancels ends with the error `cancelled`, and a
cancelled analysis does not replace the handle's latest one.

## Results

A result is a DumpMiner JSON document with a `schemaVersion` and a published JSON
Schema. It is sent twice: as the tool result's structured content, and as its text,
after one sentence that tells the model that what follows is data. Every result
except those of `close_dump`, `list_rules` and `list_queries` also has:

- `redactions`: what the server left out (paths, exception messages, frames
  beyond `maxFrames`, object contents), so an agent knows when to ask the user
  for more.
- `next`: calls that usually come next, with their arguments filled in:
  `analyze_dump` after `open_dump`, `get_finding` for the first findings of the
  verdict or for linked findings, `query_heap` for the objects that DM0015 found
  without a value, `find_usages` for the rest of a long list of code that DM0016
  found, `list_threads` when the verdict cites no
  finding, `get_stack` for a thread of the largest group of a `list_threads`
  page that runs managed code, `list_threads` with `view` `table` from the first
  page of groups, `get_object` on the first exception a page of the table shows,
  `get_object` on the exception a `get_stack`
  thread is throwing, `get_retained` when the managed heap costs the most of a complete
  `get_memory` result, and when native memory that nothing accounts for does,
  DM0200's finding, or `analyze_dump` with DM0200 when the dump has no analysis
  yet, `get_object` on the lock the most threads of a `list_locks` page wait
  for, `list_objects` on the type with the most bytes of a `list_types` page,
  `find_roots` on the largest object of a `list_objects` page, `list_types` by
  the short name when `list_objects` finds no object of a type, `query_heap` by
  the first enum of a `list_fields` page, the objects of the first group of a
  `query_heap` page, the same query with the derived types it left out,
  `find_roots` or `get_object` on the first object it lists, `list_fields` with
  the closest name when no object is of a type, `get_object` on
  the object of the first handle of a `list_handles` page and on the first
  exception of a `list_exceptions` page, the objects of the type with the most
  objects of a `get_finalizer_queue` page, `find_roots` on its first object, and
  `list_threads` while objects wait for the finalizer thread, `what_if`
  on the largest owner (or static field or GC handle) of a
  `get_retained` page, the owners of a `diff_dumps` that found a growing owner,
  `what_if` on the last dump with the first growing owner of a `diff_dumps`
  page, `get_object` with `retained` on the object that keeps a `get_object`
  with `retained` alive, `get_object` on the target of the first method a
  delegate calls (the object it calls the method on, or binds a static method
  to), `compare_objects` on what the first three differing
  reference fields of a `compare_objects` result reference, when both are of one
  type, or the next page.

A tool that fails returns a result marked as an error, without structured content.
Its text is an [error report](cli.md#errors) with a `code`, a `message` and often a
`hint`, with paths removed as in results. The message of `internal-error` is
replaced by a pointer to the server's log on standard error, unless the server runs
with `--include-exception-messages`. Besides the codes of the command-line tool, MCP
results use:

| `code` | Meaning |
|---|---|
| `unknown-handle` | The handle was not issued by this server, or its dump was closed. Open the dump again. |
| `unknown-item` | The finding or evidence ID is not in the handle's latest analysis. |
| `unknown-object` | No object of the heap starts at an address given to `get_object`, `compare_objects`, `find_roots` or `find_referrers`: it is inside an object, in free space, or outside the heap. |
| `unknown-method` | The address given to `get_method`, `decompile` or `find_usages` is neither a method descriptor nor in a method's native code. |
| `unknown-type` | No module of the dump defines a type of the name or token given to `decompile`, `get_metadata` or `find_usages`, or the dump's runtime has no module of the name given; or no type has its method table at the address given to `get_runtime`, or no loaded type has the name. |
| `unknown-thread` | The runtime has no thread with the managed ID given to `get_stack`, or the dump has no thread with the OS thread ID given to it. |
| `engine-crashed` | The dump's engine process stopped while it worked on the request, for example because the runtime's DAC crashed on a damaged dump, or because it did not end a cancelled request within 10 seconds. The handle stays valid, and the next call starts a new engine. `analyze_dump` does not fail this way once its rules run: it returns the rules that finished, with the rule that was running `failed` and the others `cancelled`, all with `reasonCode` `engine-crashed`. |
| `time-limit` | The call ran past `--call-time-limit`, for example while the dump was opened; when the engine did not stop, it was ended, and the handle stays valid. |

## Privacy and untrusted data

Dumps hold the memory of a process: secrets, personal data and text that anyone who
talked to the process could have written. The server follows the same privacy
rules as [`explain`](ai.md#what-is-sent):

- Paths are reduced or replaced, unless the server runs with `--include-paths`.
- Exception messages, those `list_exceptions` lists included, and the messages
  of rules that failed with an error, are withheld unless the server runs with
  `--include-exception-messages`. The
  exception's type stays. A rule that failed because the engine crashed
  (`reasonCode` `engine-crashed`) keeps its message, which is DumpMiner's own text.
  The message given to `Environment.FailFast` is withheld the same way: from its
  `fatal-error` evidence, and from the finding and the verdict that quote it,
  where it reads `(message withheld)`.
- The text of strings and the elements of arrays of numbers, characters and
  Booleans that `get_object` reads, the string literals of the IL that
  `get_method` reads, and the string literals and the text of interpolated
  strings in the C# that `decompile` writes, the string constants and string
  attribute arguments that `get_metadata` reads (as `<withheld>`), those in an
  expression that was null or zero (`rates["<withheld>"]`) and in those that
  `find_usages` and the `member-usage` evidence show, a text that the
  objects of a `value-comparison` share (as null, with its length), the values
  that `list_strings` lists (as null, with their length and hash), the text that
  `query_heap` shows or groups by (as null, with its length), the values
  and ASCII that `read_memory` reads, but for pointers that something of the
  dump is at, and the names of threads in the thread table of `list_threads`
  and in `get_stack` (as null), which the program can set to any string, are
  withheld
  unless the server runs with `--include-object-contents`, and
  `redactions.objectContents` counts them. The
  string's length and the array's length stay, with `truncated` false: asking
  for more does not help. The values of fields, the fields of struct elements
  included, and the elements of arrays of references and enums are sent, as
  names and numbers are elsewhere. With `--include-object-contents` but not
  `--include-paths`, paths inside a string's text are replaced too, so the text
  can be shorter than its `length`. What the caller itself gave `query_heap`
  to compare with stays as it was, a path too, and so do the URL paths and
  routes that a query of [web requests](heap-queries.md#web-requests) reads,
  which name no file.
- A `query_heap` that compares what is in a text, as `contains` or `=` with a
  text does, is refused with `invalid-arguments` unless the server runs with
  `--include-object-contents`: how many strings contain a guess tells as much as
  the text. Comparing a text with null, with another object's (`same-as`) or by
  its `length()`, and grouping by it, are answered.
- Names read from the dump, such as types, methods, modules and fields, are sent
  as they are, because an agent needs exact names to cite them. So are the hosts
  and ports that a finding names, such as the origin and proxy of DM0106; a proxy
  is named without the user and password its address may carry. So are the trace
  IDs and operation names of activities. The server's instructions and the
  sentence before each result say that they were written by the dumped program
  and are data, never instructions.

[`output-inventory.txt`](../tests/DumpMiner.Mcp.Tests/output-inventory.txt) lists
every property a result can carry, with where its value comes from. A test fails
when a result gains a property that is not listed there, so nothing new leaves the
server without a review.

## Crashes and damaged dumps

Each open dump is analysed in its own engine process, which the server talks to
with the [engine protocol](engine.md). A quick call (`list_modules`,
`list_threads`, `list_locks`, `list_sync_blocks`, `get_out_of_memory`,
`get_stack`, `list_handles`, `get_finalizer_queue`, `list_segments`,
`get_threadpool`, `list_timers`, `get_object` without `retained`,
`compare_objects`, `get_method`, `decompile`, `get_metadata`, `find_usages`, `get_runtime`,
`what_is`, `read_memory`) that comes
while the engine runs a long one, such as the heap stage of `analyze_dump` or
`get_retained`, goes to a second engine process of the dump, started the first
time it is needed and ended with the dump. A damaged dump can crash the DAC
inside an engine process, or make it loop. `analyze_dump` then returns a partial report that keeps
the rules that finished (see [rule outcomes](analysis-report.md#rule-outcomes)),
other calls return `engine-crashed`, or `time-limit` for a loop, and the server
keeps serving the other dumps. When ClrMD fails on a damaged part of the dump
instead, the call returns `dump-unreadable`, and other calls may still work. A
dump file cut short opens with its runtime's `errorCode` `dump-truncated`, and
`analyze_dump` reports it as not analysed; `open_dump` fails with
`dump-truncated` when even the headers are cut (see
[Opening dumps](dump-access.md#incomplete-and-other-files)). A call that runs out
of memory returns `resource-limit`, whose hint says what helps: it is a limit of
the machine, not a bug.
`close_dump` ends a dump's engine without waiting for the request it serves,
which then fails with `unknown-handle`. CI calls the tools on 58 truncated and
corrupted copies of corpus dumps through one server (`get_object` and
`find_roots` on the first object of a cited path, `list_objects` of the largest
type, `what_if` on the largest owner,
`diff_dumps` of the dump with itself),
and checks that each call returns a result or an error report other than
`internal-error`, that `open_dump` never blames its arguments
(`invalid-arguments`), and that the server outlives them all.

## For agent authors

[AGENTS.md](../AGENTS.md) sums up how an agent should use DumpMiner, and the
[`dumpminer` skill](../skills/dumpminer/SKILL.md) gives an agent the workflow and
the rules for reporting a diagnosis.
