# Command-line tool

`dumpminer` analyses a dump and writes the result for people (Markdown) or for
programs (JSON, SARIF). Every command runs without prompts, so scripts, CI jobs
and AI agents can call it directly. [Installing DumpMiner](install.md) says how
to get it: a command-line archive, the .NET tool, or the desktop app, which
includes it.

```shell
dumpminer analyze crash.dmp                 # Markdown report on standard output
dumpminer analyze crash.dmp --json          # the analysis report as JSON
dumpminer analyze crash.dmp --format sarif --output crash.sarif
dumpminer diff app-1.dmp app-2.dmp app-3.dmp # which live objects grew between dumps, and what keeps them
dumpminer explain crash.dmp                 # a language model explains the report
dumpminer investigate app.dmp               # a language model investigates with DumpMiner's tools
dumpminer memory app.dmp                    # where the process's memory goes
dumpminer retained app.dmp                  # what keeps the heap alive, by root and owner
dumpminer whatif app.dmp --cut root:Shop.Cache.Entries  # what removing references would free
dumpminer threads app.dmp                   # what every thread was doing, grouped by stack
dumpminer types app.dmp                     # the live objects by type, most bytes first
dumpminer types app.dmp --liveness all --by-method-table  # every object by method table, live and dead, as SOS dumpheap -stat
dumpminer objects app.dmp --type Shop.CacheEntry  # the live objects of one type, largest first, with their addresses
dumpminer objects app.dmp --min-bytes 85000 # the largest live objects of every type
dumpminer query app.dmp --type Shop.Order --where "Status = Paid" --group-by TenantId  # objects by the values of their fields
dumpminer query app.dmp --ready biggest-collections  # a query that comes with DumpMiner
dumpminer fields app.dmp --type Shop.Order  # the fields a query can use for the objects of a type
dumpminer queries                           # the queries that come with DumpMiner, and what can be changed in each
dumpminer handles app.dmp                   # the GC handles: strong, pinned, weak, dependent, with their objects
dumpminer finalizer app.dmp                 # the objects whose finalizers are still to run, queued ones first
dumpminer segments app.dmp                  # the managed heap's segments or regions and the memory each holds
dumpminer strings app.dmp                   # the text kept more than once, the most bytes in extra copies first
dumpminer sync-blocks app.dmp               # every entry of the sync block table, as SOS syncblk -all
dumpminer verify-heap app.dmp               # the heap checked for corruption, as SOS verifyheap
dumpminer out-of-memory app.dmp             # the allocation each GC heap could not make, as SOS analyzeoom
dumpminer exceptions app.dmp                # the exception objects on the heap, thrown, live and garbage
dumpminer object app.dmp 0x7f3a2c01d2e8     # one object: its header, fields, an array's elements or a string's text
dumpminer object app.dmp 0x7f3a2c01d2e8 --retained  # also what it keeps alive and what keeps it alive
dumpminer roots app.dmp 0x7f3a2c01d2e8      # why one object is alive: the roots that reach it, and how
dumpminer referrers app.dmp 0x7f3a2c01d2e8  # what references one object: roots, and objects by field or element
dumpminer method app.dmp 0x7f3a80586868     # one method by a frame's address: its IL, exception clauses, locals and native instructions
dumpminer decompile app.dmp 0x7f3a80586868  # the C# of that method; a type by its name; a module with --project <folder>
dumpminer metadata app.dmp App.dll          # a module's references and types; a type's members with App.dll!Namespace.Type
dumpminer usages app.dmp Shop.Order.Customer  # the code that sets a field, and that uses it without a check for null
dumpminer rules --json                      # the rules this version runs
dumpminer schema                            # the JSON Schema of the report
dumpminer eval artifacts/corpus             # precision and recall of the rules on a labelled corpus
dumpminer eval-investigate artifacts/corpus --held-out  # how often a model finds each case's problem without its rule
dumpminer mcp                               # serve AI agents over the Model Context Protocol
```

## Commands

### `analyze <dump>`

Runs the analysis rules on the dump and writes the report: the verdict, each
finding with its evidence, and the outcome of every rule, including the
problems it ruled out.

| Option | Meaning |
|---|---|
| `--format markdown\|json\|sarif` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json`. |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. The file cannot be the dump or the DAC. |
| `--rule <id>` | Run only this rule. Repeat the option to run several: `--rule DM0001 --rule DM0002`. Default: all rules. |
| `--max-cost stacks\|heap` | `stacks` runs only the rules that read thread stacks, which is fast on any dump; `heap` (default) also runs the rules that walk the heap. |
| `--time-limit <seconds>` | The most time the analysis may take, opening the dump included. Default: 1800 (30 minutes); `0` for no limit. See [Damaged dumps](#damaged-dumps). |
| `--dac <file>` | The DAC library to use instead of searching for one. |
| `--no-verify-dac-signature` | Do not check the DAC signature on Windows. Use it only for dumps from a trusted source. |
| `--symbol-server <url>`, `--symbol-cache <dir>`, `--offline` | Where to download the DAC from and keep it; see [Opening dumps](dump-access.md). |
| `--program <folder>` | Folder with the program's files, such as its publish folder, for the code the dump leaves to them. A computer that did not write the dump needs it; see [A dump from another computer](dump-access.md#a-dump-from-another-computer). |

The Markdown report shows up to ten pieces of evidence of a kind for a finding, such
as the exceptions of ten threads, and says how many more there are. The JSON report
has them all.

The JSON report is described in [The analysis report](analysis-report.md). The
SARIF report follows SARIF 2.1.0: findings are `fail` results; ruled-out,
not-applicable and inconclusive rules are `pass`, `notApplicable` and `open`
results; and rules that failed, were skipped or were cancelled are tool
notifications. The role, confidence, subjects and `notChecked` of a finding
are in its `properties`, and so is the `reasonCode` of a rule that has one.

A process can load more than one .NET runtime, and the rules check only the
first one that opens. The verdict then names it, and says of each other runtime
that the rules do not check it or why it could not be opened. A runtime that
could not be opened makes the report `partial` and the exit code 1, also when
every rule decided.

Ctrl+C cancels the analysis. The report is still written: the rules that did not
finish are marked `cancelled`, and the exit code is 1. If the dump is still being
opened, there is no report yet, and the command ends with the error `cancelled`.
A second Ctrl+C ends the process at once.

#### Damaged dumps

The .NET runtime's data access library (DAC), which reads the dump, can crash or
loop forever on a damaged dump, and neither can be caught or cancelled inside
the process that calls it. So `analyze`, `explain` and `eval` run each analysis
in a separate engine process (`dumpminer engine`, see
[The engine protocol](engine.md)), and an analysis never crashes or hangs the
command. `info`, `modules`, `threads`, `stack`, `locks`, `types`, `objects`, `object`, `compare-objects`, `method`, `decompile`, `metadata`, `usages`, `roots`, `referrers`, `diff`, `retained`, `whatif`, `memory` and the series
cases of `eval`, which compare dumps, still read dumps in their own process and
have no time limit.

- When the analysis runs past `--time-limit`, the rule that is running is asked
  to stop. A rule stuck in the DAC does not stop, so 5 seconds later DumpMiner
  cancels the request, and 10 seconds after that it ends the engine process. The
  report keeps every rule that finished. The rule that was running and the rules
  after it are `cancelled` with `reasonCode` `time-limit`.
- When the engine process crashes, the report keeps every rule that finished.
  The rule that was running is `failed` and the rules after it are `cancelled`,
  all with `reasonCode` `engine-crashed`.

In both cases the report's status is `partial`, its verdict is never
`no-findings`, and the exit code is 1. If opening the dump runs past the limit,
there is no report, and the command ends with the error `time-limit` (exit code
1); if the engine crashes while it opens the dump, the error is `engine-crashed`
(exit code 2).

Reports contain absolute paths on the machine that ran the analysis (the dump,
the runtime module, the DAC), which can include a user name. Review a report
before you attach it to an issue or share it.

### `diff <dump> <dump> [<dump>...]`

Compares dumps of one process, oldest first, and says which types of live
objects grew, and which owners (a root and a chain of types) keep the growth
alive: rose from every dump to the next, by at least 1 MiB or 1,000 objects in
all, an equal share in every interval. Garbage is never growth. [Comparing dumps](diff.md) describes
what is counted, the report and the limits.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`diff-report.schema.json`](../schemas/1.3/diff-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. The file cannot be one of the dumps or the DAC. |
| `--top <n>` | List at most this many changed types, and as many changed owners, growing ones first; `0` lists all. Default: 50. |
| `--skip <n>` | Leave out this many changed types, and as many changed owners, first, each list in its own order. Default: 0. |
| `--min-bytes <n>`, `--min-count <n>` | How much a type or an owner must gain over the series, its share in every interval, to count as growing. Defaults: 1048576 and 1000. |
| `--no-owners` | Compare types only: skips measuring owners, a second pass over each heap. The report's `owners` is `null`. |
| `--dac`, `--no-verify-dac-signature`, `--symbol-server`, `--symbol-cache`, `--offline`, `--program` | As for `analyze`, for every dump. |

`types` and `owners` are [pages](#pages-of-a-list) of every changed type and
owner. The verdict weighs every changed type, whichever page is
listed, and an owner names its parent by signature, whether or not the parent is
on the page.

Progress, one line per dump, goes to standard error. The exit code is 0 when
every dump was compared and 1 when one could not be, such as a minidump, or when
the owners of one could not be measured; the report is written in both cases.

### `explain <dump or report>`

Asks a language model, on this machine by default, to explain a dump's analysis
or a report written by `analyze --json`. Every statement must cite the report's
evidence; statements the evidence does not support are shown as rejected.
Exception messages and file paths are not sent unless asked for, and
`--dry-run` shows exactly what would be. A dump is opened and analysed with the
same DAC, symbol and `--time-limit` options as `analyze`. [Explanations by a language model](ai.md) describes
the options, the providers, what is sent and how statements are checked.

### `investigate <dump>`

Lets a language model, on this machine by default, investigate a dump with the
MCP server's tools: six fixed opening calls, then up to `--max-tool-calls` calls
it chooses (default 8, at most 24; 0 concludes from the opening alone). Its
conclusion and statements must cite the tool results, and a diagnosis they do
not hold is lowered to inconclusive. The rules' verdict stands. Tool results
follow the MCP server's privacy settings: `--include-paths`,
`--include-exception-messages` and `--include-object-contents` keep what is
withheld by default, and `--dry-run` makes the opening calls and shows exactly
what would be sent first. `--question` asks a question instead, which the model
answers with the evidence it rests on, and `--about <kind>:<value>` says what it
is about (`object`, `lock`, `type`, `thread`, `module`, `finding`, `evidence` or
`method`), so DumpMiner shows the model that place first. `--trace-sources`
names your observability MCP servers, which the model may then ask about a trace
the dump shows. The model options are `explain`'s, and the dump options are
`analyze`'s but `--dac` and `--time-limit`. [Investigations by a language
model](investigate.md) describes the steps, the check, the output and the errors.

### `info <dump>`

Shows the dump's operating system and architecture and the .NET runtimes in it,
and opens each runtime with a matching DAC, from this machine or a symbol server.
It takes the same DAC and symbol options as `analyze`. When a runtime cannot be
opened, `errorCode` says why; the codes are listed in
[Opening dumps](dump-access.md#errors). `--json` writes the same data as the
`dump` property of the analysis report
([`dump-info.schema.json`](../schemas/1.3/dump-info.schema.json)).

`entryAssembly` names the app: the file name, without `.dll` or `.exe`, of the
program the runtime was started with, so a process started as
`dotnet Shop.Api.dll` shows `Shop.Api`. The runtime records it on the managed
heap; in a dump without the heap, DumpMiner reads the assemblies' headers
instead and names the one with a managed entry point. A Windows dump written
without the heap holds neither, so it names no app. `capturedAt` is when the dump was
written, which only Windows minidumps record; DumpMiner does not use the file's
modified time instead, because a copied dump has the time of the copy.

`programFiles` says whether the code of the program's own assemblies can be read,
from the dump or a file of the same build, and names those it cannot; `--program`
gives the folder that holds them
([A dump from another computer](dump-access.md#a-dump-from-another-computer)).

`threads` is the number of live .NET threads, the ones that
[`threads`](#threads-dump) groups by stack. The runtime also lists threads that have
ended and those not started yet, which are not counted; SOS's `clrthreads` counts
them in its `ThreadCount`.

`managedHeapCoverage` is the share of the managed heap's objects that the dump
holds, from 0 to 1. A dump written without the heap (for example a crash dump of
type Normal) still lists every heap segment, so `managedHeapBytes` looks normal;
only a coverage of 1 means the dump holds every object byte.
`managedHeapWalkable` says whether a heap walk still sees every object and
reference: macOS leaves memory a process never touched out of its dumps, such
as the unused end of a large array. That memory reads as zeros, so it costs
coverage but no object or reference. A
dump written in the middle of a garbage collection is never walkable, even when
it holds every byte, because the collector can leave objects in a state a walk
cannot step over.

### `memory <dump>`

Shows where the process's memory goes: the managed heap by generation, the
runtime's own heaps, thread stacks, images, mapped files, and native memory that
none of these accounts for, each byte counted once. `--json` writes the result
([`memory-report.schema.json`](../schemas/1.3/memory-report.schema.json)), and
`--no-free-space` skips the heap walk that measures free space between objects.
It takes the same DAC and symbol options as `analyze`. The exit code is 1 when
some categories could not be measured: the dump does not describe all of the
process's memory, such as a minidump written without the heap, or no runtime in
it could be opened. See [Memory composition](memory.md).

### `modules <dump>`

Lists the modules in the dump: the PE modules, then on Linux and macOS the
native libraries, which are not PE files, with their build ID and, for .NET's
own, version. `--extract <folder>` writes the PE modules as files into
a new or empty folder, `--name <text>` keeps only modules and libraries whose file name
contains the text (repeat it for several), `--image` also reads what each PE
module's file says about itself (PE and CLI headers, assembly attributes, PDB,
signature, imports, exports and version resource), and `--json` writes the result
([`module-report.schema.json`](../schemas/1.3/module-report.schema.json)). It takes
the same DAC and symbol options as `analyze`. The exit code is 1 when a runtime
could not be opened or a module could not be extracted complete. See
[Extracting modules](modules.md).

### `mcp`

Serves DumpMiner to AI agents over the Model Context Protocol on standard input
and output, until the input ends. Each open dump is analysed in its own engine
process, so a dump that crashes the runtime's DAC does not stop the server, and a
call that runs past `--call-time-limit` (1800 seconds by default) is stopped. Paths
and exception messages are left out of results unless
`--include-paths` or `--include-exception-messages` is given. No tool writes
files unless `--write-files-to <folder>` is given, which offers the tools that
write files, such as a dump's modules, into that folder. No tool runs code from
a dump unless `--allow-reproduce` is given, which offers `reproduce_exception`. See
[Serving AI agents over MCP](mcp.md) for the setup, the tools and the options.

### `retained <dump>`

Shows what keeps the live objects alive: the bytes that each root, and each
owner (a root and a chain of types), would free if it let go. Owners nest, and
each has a signature that is the same for the same ownership in another dump.
See [Retained size and owners](retained-report.md).

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`retained-report.schema.json`](../schemas/1.3/retained-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many roots and owners; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many of the largest roots, and as many of the largest owners, first. Default: 0. |
| `--min-bytes <n>` | List only roots and owners that retain at least this many bytes. Default: 1048576. |

`roots` and `owners` are [pages](#pages-of-a-list) of every root and owner that
retains `--min-bytes`, largest first. An owner names its parent by signature;
the parent is on the same page or an earlier one.

It takes the same DAC and symbol options as `analyze`. The exit code is 1, with a
`failed` report that has no heap, when no runtime could be opened or the dump
does not hold the whole heap (`reasonCode` says which); and 1, with a `partial`
report, when the heap was measured but another runtime in the dump could not be
opened. A heap too large to index, or a temporary folder without room for the
reference graph, fails with `resource-limit` and exit code 2.

### `whatif <dump> --cut <cut>`

Shows what the garbage collector would free if some references were gone, and
what would keep the rest alive. See [What if](whatif-report.md).

| Option | Meaning |
|---|---|
| `--cut <cut>` | References to remove: `root:<name>`, `field:<Type>.<field>` or `owner:<signature>`. Required; repeat to remove several together. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`whatif-report.schema.json`](../schemas/1.3/whatif-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many freed types and owners; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many of the freed types, and as many of the owners, that free or retain the most first. Default: 0. |
| `--min-bytes <n>` | List only freed types and owners of at least this many bytes. Default: 1048576. |

`freed.types` and `owners` are [pages](#pages-of-a-list) of every freed type and
owner of at least `--min-bytes`, largest first.

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`. A cut that matches no reference in the dump fails with
`invalid-arguments` and exit code 2.

### `threads <dump>`

Shows every thread of the dump and what every live managed thread was doing,
also where no rule found a problem.

First a table of the threads, as SOS's `clrthreads` lists them (`threadList` in
JSON): one row for each thread the runtime knows, also those that ended and wait
for their `Thread` object to be collected, and those that have not started
(`unstarted` in `stateFlags`), in the runtime's order, then one row
for each operating system thread of the dump that the runtime has no record of,
in the dump's order, such as the threads of native libraries. A row has:

- `debuggerIndex`, the thread's number in the dump, which SOS's `threads` and
  the `DBG` column of `clrthreads` show (`XXXX` there, null here, for a thread
  that ended or has not started); `managedThreadId`, null for an OS thread the runtime does not
  know; `osThreadId`; and `address`, the runtime's own thread object (SOS's
  `ThreadOBJ`).
- `name`, the `Name` the program or the runtime gave the thread, such as
  `.NET TP Worker`.
- `roles`, what the thread is for, from a closed list: `main` (the thread that
  ran `Main`), `finalizer`, `gc` (a background GC thread), `thread-pool-worker`,
  `thread-pool-io` (an I/O completion thread), `thread-pool-gate`,
  `thread-pool-wait`, `thread-pool-io-poller`, `timer` and `socket-engine`. They
  come from the runtime's flags (the finalizer, the GC's threads, and the thread
  pool's worker and completion port flags, which `clrthreads` tags as
  `(Finalizer)`, `(GC)`, `(Threadpool Worker)` and
  `(Threadpool Completion Port)`), from the names the runtime gives its threads
  (`.NET TP Gate`, `.NET Timer`, `.NET Sockets`), and from the method a thread's
  stack starts in, such as `TimerQueue.TimerThread`. The gate thread carries the
  worker flag; it is `thread-pool-gate` only. On Linux the main thread is the
  one whose ID is the process's. A thread none of these name has no role.
- `state`, the runtime's state word as `clrthreads` prints it, and `stateFlags`,
  its bits by name as SOS's `threadstate` lists them; `gcMode` (`cooperative`
  while the thread runs managed code, `preemptive` otherwise); `lockCount`, the
  monitors the thread holds as the runtime counts them, `-1` where it does not
  count them, as .NET 10 and 11 do not even for a thread that holds monitors
  ([`locks`](#locks-dump) lists who holds what); `apartment`, the COM
  apartment as COM itself records it for the thread on Windows, as `clrthreads`
  reads it (`none` elsewhere); `isBackground`; `isAlive`.
- `currentException`, the exception the thread is throwing or handling;
  `stackBase` and `stackLimit` where the dump records them; `allocationContext`,
  the range the thread allocates small objects into, null when it has none;
  `domain`; and `stackSignature`, the signature of the thread's group.

Then the live managed threads grouped by identical stack, most threads first,
each group with its stack, innermost frame first. A group is the `thread-group`
evidence that rules cite in the [analysis report](analysis-report.md#evidence),
with the same `stackSignature`, which is the same for the same stack in another
dump of the same code.

The corpus tests check the table against SOS `clrthreads`, `threads` and
`threadstate` on every corpus dump: the counts above the table, and for each
thread its index, IDs, thread object, state word and its bit names, GC mode,
allocation context, domain, lock count, apartment, exception and tags.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`thread-report.schema.json`](../schemas/1.3/thread-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. The exit code is 1, with a
`failed` report that has no groups and the `reasonCode` `no-runtime`, when no
runtime could be opened; and 1, with a `partial` report, when the threads were
read but another runtime in the dump could not be opened, or a damaged dump lost
threads or what they run (`dump-damaged`).

### `stack <dump> --thread <id>`

Shows one thread's stack, innermost frame first: for each frame its method with
its signature and method descriptor, the module, the stack pointer and
instruction pointer, where the frame stands in its method's IL and source, its
arguments and local variables with their values there, and the objects the frame
keeps alive; on x64 Windows and Linux dumps also the native frames between and
around them. Take the thread's managed ID from `threads`, `locks` or a finding,
or name the thread by its operating system ID with `--os-thread`, as `threads`,
native debuggers and crash reports give it. The report starts with the thread's
row of the thread table (`threadDetails`), as [`threads`](#threads-dump) lists
it. An OS thread the runtime has no record of never ran .NET code: the report has
its row, `thread` null, `threadNote` `no-runtime-thread`, and its native frames.

- The IL offset is the runtime's own map from native code to IL, asked of the
  runtime's data access library for the frame's instruction, as SOS and debuggers
  ask it. So a frame that still runs another version of its method's code than
  the current one, such as tier-0 code or code compiled to replace a long-running
  loop on the stack, has the offset of the code it runs. For every frame but the
  innermost, the instruction is the call the frame made, as debuggers show it, not
  the instruction it returns to. Below a `FaultingExceptionFrame` it is the one that
  the processor refused, such as the read through a null reference, where SOS takes
  the one before it, which can be another statement's. An instruction in the
  method's prolog or epilog, in a stub that .NET makes, or one the runtime maps to
  no IL, has no offset and `ilOffsetNote` says which.
  Where the library has no map for the instruction, as for the precompiled
  marshalling code of some platform calls, the map of the method's current native
  code is read, as ClrMD offers it; when that has none, `ilOffsetNote` is
  `map-not-read`, or `other-code` when the frame runs another version. Runtimes
  older than .NET 5, .NET Framework among them, only have that map read: their
  library can answer with the statement before the instruction, and SOS reads
  their map too.
- An async method that .NET 11 runs without a state machine (runtime async) can
  stand in two frames in a row. The inner one runs the method's own code. The
  outer one is a wrapper the runtime writes around the method, for a caller that
  wants its task: it has the method's name and a method descriptor of its own,
  and runs IL that is not the method's. Its `ilOffsetNote` is `async-wrapper`, it
  has no source line, and `variablesNote`, `async-wrapper` too, says why its
  locals are not listed.
- The source line comes from the module's portable PDB, the last line that starts
  at or before the IL offset, as SOS and debuggers choose it. The PDB is looked
  for where the module's debug directory says it was written, next to the module,
  embedded in the module, in the symbol cache, and, for the modules of a .NET
  runtime only, on the symbol servers; a PDB counts only when its ID is the one
  the module records. Other modules' PDBs are never looked up on a server,
  because their names and IDs describe your program. `sourceNote` says why a frame
  has no line: no PDB, a PDB that was not found (the dump's symbol notes say
  where to put it), a Windows PDB, which DumpMiner does not read, or no line for
  the instruction.
- The objects a frame keeps alive are the references the runtime's garbage
  collector reports for it: each in a stack slot, with the register and offset
  the slot is addressed from (`rbp-0x90`), or in a register, and whether it points
  inside the object or pins it. A reference that points inside the object, as a
  `ref` local, an `in`, `out` or `ref` argument or a `Span<T>` does, has the
  address it holds, read from its slot, in `interiorAddress`; a register's is
  not read, and is null. A catch or finally block runs as a separate frame
  and reports the locals of the method it belongs to, so its slots can lie in
  that method's frame further out. An argument can lie in the caller's frame,
  where the caller passed it or, on Windows x64, where the callee stores it. A ref
  to a location on the stack, such as the `this` of a struct's method, is not a
  root: the frame that owns the location lists what it references. Dumps of Linux
  and macOS do not record a thread's stack bounds; `stackBase` and `stackLimit`
  are then null.
- A frame's arguments (`this` first) and local variables are read through the
  runtime's data access library, from where the JIT recorded that each one lives
  at the frame's instruction, as SOS's `clrstack -a` reads them: a stack address
  (`home`), a register, which a caller's frame reads from where the methods it
  called saved it, or nowhere. Unoptimized code keeps every variable on the stack.
  In optimized code, the JIT often records no location: the code no longer needs
  the variable, or keeps it where the record has no form for it, as a `decimal`
  whose parts are in several registers. Such a variable is `available: false`, with
  no value, whether or not the code still has it. Each variable has its declared
  type from the method's signature: a value's value reads as an object field's
  does, a reference has the address and the type of the object it references, and
  a struct on the stack has its fields. A local is named as the module's PDB names
  its slot where the frame stands; a variable the compiler made for itself, and
  every local of a module whose PDB is not read, has no name, and the page calls
  it by its slot, `V_0` on, as the IL does. Fields of a struct in registers, or of
  a generic struct, whose type the dump does not describe by name, are not read.
  `variablesNote` says why a frame's variables, or the stack's, were not read:
  DumpMiner reads them from dumps of x64 processes, with the runtime's data
  access library, which can fail to read a frame's variables from the dump, and
  a frame's locals need the method's IL header, which lists them.

On .NET 10 and earlier, the runtime's data access library crashes the reading
process while it reports the references of a thread that throws an exception
from managed code; SOS's `gcroot` crashes on such a dump too. For such a thread
the report lists no roots, each frame's `roots` is null, and `rootsNote` is
`exception-dispatch`. .NET 11 reads them.

A stack is walked from the registers the dump saved for the thread, with one
exception. .NET calls some short native functions, such as the one that reads the
clock, without a mark on the stack (`[SuppressGCTransition]`), and code that
belongs to no method, such as the write barrier, never leaves one. A thread that
the dump stopped there runs managed code, and the runtime's own walk, SOS's `clrstack`
with it, lists none. In x64 dumps of Windows and Linux, DumpMiner unwinds the
native frames down to the managed code and starts the walk there: the stack shows
the methods, their references and the values of their variables, but for a variable
in a register that the native code may have changed, which reads as not available.
A dump that lacks what this takes, such as a minidump of Linux, shows no .NET frame,
and [DM0005](rules/DM0005.md) and [DM0011](rules/DM0011.md) then say that they did
not see what the thread runs.

For a thread the dump holds no registers for, the report lists no frames and `rootsNote` is
`no-thread-context`. For a thread whose stack a damaged dump lost, because its memory is
missing or reads as zeros, it is `stack-not-in-dump`, and only the native frame at which the
thread stopped is listed. When the runtime's walk finds no .NET frame, `rootsNote` is
`no-frames`: the thread runs no managed code, or it stopped in native code that
the walk cannot get past, as a thread that overflowed its stack can on Windows.
For a stack overflow, `analyze` then reads the methods that recursed from return
addresses on the stack ([DM0013](rules/DM0013.md)). A thread that throws, whose
walk shows frames of the runtime but no .NET method, gets `no-frames` too: an
exception in flight means managed code runs there, so its stack is not taken
for one that runs no managed code.

A dump stops each thread at whatever instruction it ran, and the runtime reports
what a frame holds exactly only where it can stop the method for a garbage
collection: in code compiled to be interruptible, or at a safe point, the return
address of a call (`method` lists both, `codeHeader.stopPoints`). The frame a
thread runs can be stopped elsewhere, as in the method's prolog or an epilog,
where the frame is not yet or no longer set up, or between the calls of code
compiled to be stopped only at calls. The runtime reports the frame there anyway,
as SOS's `gcroot` shows it, but not exactly: a reference held only for some
instructions, as in a register, can be missing, or listed after it is gone; and
in the prolog or an epilog, a slot listed can be part of the frame that called
it. The report keeps them,
and that frame's `rootsNote` is `stopped-outside-safe-point`.

The runtime finds what a frame holds in the GC information of its code. Where
neither the dump nor the module's file holds it, as a Windows heap dump holds
only the first bytes of it for most code compiled while the process ran, the
runtime reports nothing the frame holds, and the frame's `rootsNote` is
`gc-information-missing`: the frame may hold objects all the same. For every
other frame `rootsNote` is null. DumpMiner reads the GC information of x64 and
Arm64 code.

The runtime's walk stops at 4,096 frames: a stack that overflowed holds hundreds
of thousands, and the innermost show the recursion. The report then lists those
read, `frames.total` counts them and `frames.totalIsLowerBound` is true: the
thread has more frames, and its outermost are not listed. The root paths of
`roots` list the stack slots of the same frames.

A thread that runs no managed code holds no references the garbage collector
finds: its stack has no frame of a managed method, the runtime frames on it
report none, and no exception is in flight on it. The background GC thread is one, and so are the finalizer thread
and the tiered compilation thread while they wait for work. A word on such a
stack that holds an object's address is left from earlier work, so the report
lists no roots for the thread and `rootsNote` is `no-managed-code`. `roots`,
`retained`, `whatif`, `diff` and the heap rules do not count such a stack
either. The runtime's own code can also protect objects for a thread; .NET 11
records which, and a thread it protects any for is still counted.

Native frames (`kind` `native`) are unwound on x64 Windows and x64 Linux dumps, as
a native debugger unwinds them, and placed by stack address among the frames .NET
lists, innermost first; on other platforms `nativeFramesNote` is
`unsupported-platform` and the stack lists the frames .NET knows.

- Native code is unwound from every point where its registers are known: the
  registers the dump saved for the thread (`foundBy` `thread-context`), and
  those the runtime recorded where managed code was left for native code, at its
  transition frames (`runtime-frame`), such as the native code that started a
  thread or that called a managed callback. From each, a frame's caller is found
  with the unwind information of the frame's module: on Linux the `.eh_frame`
  call frame information, which the runtime's dump writer keeps in the dump for
  every module, and on Windows the module's function table and unwind codes
  (`unwind-table`), or, for a function the table does not list, the return
  address on top of the stack (`leaf-function`). A thread can also stop in a
  precode, the stub in no module that a call to a method goes through to the
  method's code or to the runtime to compile it; it keeps nothing on the stack
  either, so its caller is found the same way. So is that of a thread stopped in
  the page that Windows 11 24H2, Windows Server 2025 and later map right after
  ntdll's image, in no module, with Control Flow Guard's check of every indirect
  call, whose unwind information says the same. So is that of a thread stopped
  in the runtime's write barrier, the code that stores a reference in an object,
  which the runtime copies to memory in no module: it is recognized by the
  addresses in it that the runtime's own data holds. A thread can stop in
  another stub of the runtime too, such as the one through which a call to an
  interface's method finds the method that implements it, which saves up to two
  registers on the stack at times. No list tells where all of them are: code in
  no module that a thread runs in cooperative mode, and that is no compiled
  method's, is taken for one when the return address to compiled code is where
  such a stub leaves it. And the caller is found the same way for a thread
  stopped at an entry of an ELF module's procedure linkage table, the stub
  through which a call reaches a function of another module, which linkers write
  no call frame information for: the entry is recognized by its jump, read from
  the dump, else from a file of the same build. A call through a bad function
  pointer stops the thread at an address where it can run nothing, such as 0 for
  a null pointer. The caller is found the same way there, but only when the code
  proves it: the return address must follow a call that goes to this address, or
  a call to a function that ends with a jump to it. A return address that was
  overwritten leads to such an address too, and no call does: the stack shown
  ends there, where a debugger can go on with a caller that is none. The frame
  a signal handler or the exception dispatcher interrupted stands at the
  instruction that was running, such as the one that faulted
  (`interrupted-context`). A signal handler that runs on a stack of its own,
  as the runtime's does when native code crashes or the stack overflows, has
  its frames listed innermost, before the code it interrupted.
- A module's unwind information is read from the dump, else from a file of the
  same build: where the dump says the module was, in the symbol cache, and, for
  the files of a .NET runtime only, on the symbol servers.
- A native frame is named `module!function+0x1d` when the function that holds
  the instruction is named, else `module+0x98e31` (`moduleOffset`), else by its
  address when no module holds it. `symbolFrom` says where the name comes from,
  in the order native debuggers look:
  - an ELF module's full symbol table, in its file of the same build
    (`symbol-table`), which names the functions it does not export too;
  - the separate debug file that a stripped ELF module's symbol table went to
    (`debug-file`): by the module's build ID under `/usr/lib/debug/.build-id/`;
    by the name its `.gnu_debuglink` records (checked by its CRC-32) next to the
    module, in a `.debug` folder next to it, or under `/usr/lib/debug`; as
    `<module>.dbg` next to the module, where `dotnet-symbol` puts the .NET
    runtime's; and in the symbol cache as `_.debug/elf-buildid-sym-<build ID>/_.debug`;
  - a Windows module's PDB (`pdb`), matched by the GUID and age its debug
    directory records: at the path its build wrote, next to the module, and in the
    symbol cache as `<name>.pdb/<GUID><age>/<name>.pdb`. Its procedures name every
    function the compiler described, static ones too; a PDB stripped to its public
    symbols, as symbol servers publish most, names the others;
  - the functions the module exports (`exports`), which it keeps in memory.

  For the modules of a .NET runtime only, as for its unwind information, the
  debug file is also read from the symbol servers, unless `--offline`; no name of
  the application's own files leaves the machine. Only the parts that name
  functions are downloaded, with range requests, and kept in the symbol cache:
  about 2 MB of libcoreclr.so's 130 MB debug file, which is mostly DWARF. A server
  that sends only whole files is not used for them. PDBs are not downloaded: a PDB
  is read whole, and coreclr.dll's is about 45 MB; put one in the symbol cache or
  next to the module to have it read. A C++
  name is shown as debuggers show a frame's function: decoded, without its
  parameter types, with template arguments as `<…>`
  (`WKS::gc_heap::mark_object_simple`); a name DumpMiner does not fully decode is
  shown as recorded. A symbol with a size names its function exactly; a PE export
  or a PDB's public symbol has none, so on Windows the function table says where a
  function starts, and a frame in a function with no symbol is named by the
  nearest symbol before it only when no other function starts between them, with
  `symbolIsExact` false.
- The runtime keeps no record of the native code that called the outermost
  managed frame, such as the runtime code that runs the program's entry point.
  When that frame's method was precompiled, the unwind information its module
  holds for the method finds the caller, and native frames go on from there.
- Nothing is guessed: where unwinding cannot go on, the last frame it reached has
  an `unwindNote` that says why, and no frame past it is shown. The outermost
  managed frame has `no-caller-registers` when native code called it and neither
  a transition frame nor precompiled unwind information gives the caller's
  registers, as for an entry point compiled at run time. On Windows, the
  runtime's walk of a thread whose stack overflowed lists no managed frame: its
  native frames end at the exception dispatcher, whose caller, the managed code
  that overflowed, gives it `managed-code-not-listed`.
- The runtime's own walk can end early too, where the dump lacks what the runtime
  keeps about the code of the next caller. The last managed frame then has
  `caller-memory-missing`: the thread did not start there. A heap dump that .NET
  10 writes on Windows lacks this for some code compiled while the process ran,
  such as generic methods, below a thread that stopped in native code which .NET
  calls without a mark on the stack.

The corpus tests compare every native frame of every thread of every corpus dump
with the platform's native debugger, by instruction and stack pointer: of Linux
with gdb's, up to the first managed frame, which gdb does not unwind, and on a
thread that runs no managed code, every frame; of Windows with cdb's, which
unwinds managed code with the runtime's help, every frame. Another test unwinds
every thread over the dump's memory with bytes changed: each walk ends with a
note, and none fails.

```sh
dumpminer stack app.dmp --thread 7
dumpminer stack app.dmp --os-thread 0x1e58
```

The corpus tests check every thread of every corpus dump against SOS
`clrstack -all`, with no symbol server: the same frames, stack pointers,
instruction pointers, methods and source lines. The class of the runtime's IL
stubs, which SOS calls `ILStubClass`, is `(dynamicClass)` here, as ClrMD names
it. A frame of a dynamic method, such as the code of a compiled regular
expression, has the runtime's name, `DynamicClass.Regex1_Scan` as SOS prints
it, and the method's descriptor; no module defines such a method, so the frame
has no module or source line, and `method` reads no code of it. They also check
that each root is one the runtime reports for the thread, that its slot holds
the object's address, and that each ref to the stack the report leaves out is
listed by the frame that owns the location. They check the arguments and locals of every frame
against SOS `clrstack -a -all`: the same count, names, availability, place and
value.

| Option | Meaning |
|---|---|
| `--thread`, `-t <id>` | The thread's managed ID. Give it or `--os-thread`. |
| `--os-thread <id>` | Instead of `--thread`, the thread's operating system ID: `0x` and hexadecimal digits, or decimal digits. Any thread of the dump, also one the runtime has no record of, whose frames are then all native. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`stack-report.schema.json`](../schemas/1.3/stack-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | Show at most this many frames; 0 shows all. Default: 100. |
| `--skip <n>` | Leave out this many frames first, from the innermost. Default: 0. |

It takes the same DAC and symbol options as `analyze`. The exit code is 2, with
the error `unknown-thread`, when the runtime has no thread with that managed ID or
the dump no thread with that operating system ID; 1,
with a `failed` report and the `reasonCode` `no-runtime`, when no runtime could be
opened; and 1, with a `partial` report, when the stack was read but another
runtime in the dump could not be opened.

### `locks <dump>`

Shows the locks that threads wait for: each lock's object and kind, the thread
that holds it and the threads blocked acquiring it, by the lowest waiting thread,
and the threads blocked on a lock their stack does not identify. It is the table
of who holds what, from which a reader sees a cycle of threads that each hold
the lock the next one waits for, or many threads queued behind one owner. Thread
IDs are managed thread IDs, as `threads` shows them. It covers monitors (the C#
`lock` statement) and `System.Threading.Lock`; events, semaphores, tasks and
reader-writer locks record no owner and are not listed. The locks are those the
rules cite as `lock-table` evidence in the [analysis report](analysis-report.md#evidence).

Each lock also has its `state`, as the runtime keeps it and SOS `syncblk <index>`
shows it: whether it is kept in the object's header (a thin lock), in a sync
block or, from .NET 9, in a `System.Threading.Lock`; the sync block's index and
address; `monitorHeld` as SOS prints it (on .NET 10 and earlier, 1 for the
holder plus 2 for each waiter; on .NET 11, whose monitors keep their waiters in a
`System.Threading.Lock`, 1 while a thread holds it); the recursion count; the waiters the runtime counts; the holder's
runtime `Thread` object; and the `System.Threading.Lock` behind a monitor on
.NET 11. The state is null where the dump does not say. `sync-blocks` lists every
entry of the sync block table, those no thread waits for included.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`lock-report.schema.json`](../schemas/1.3/lock-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many locks; 0 lists all. Default: 0. |
| `--skip <n>` | Leave out this many locks first. Default: 0. |

`locks` is a [page](#pages-of-a-list) of every lock. `waiting` counts the threads waiting
for any lock, and `unknownWaiters` lists all of them, whichever page is listed.

It takes the same DAC and symbol options as `analyze`. The exit code is 1, with a
`failed` report that lists no locks, when no runtime could be opened
(`no-runtime`) or the dump does not hold the heap that locks and their owners
are read from, as a minidump (`heap-not-in-dump`); and 1, with a `partial`
report, when the locks were read but another runtime in the dump could not be
opened, or a damaged dump lost what some threads run or wait for, so that the
report can lack waiting threads (`dump-damaged`).

### `types <dump>`

Shows the live objects of the heap by type, most bytes first: for each type,
how many objects are live and how many bytes they take, each counted by its own
size. Live objects are those the garbage collector would keep, the same that
`retained` measures; types of the same name in several application domains or
load contexts add up.

`--liveness dead` counts the objects nothing keeps alive any more, which the next
collection of their generation frees, and `--liveness all` counts both, with
each type's live and dead objects apart. `--generation` counts the objects of
one part of the heap only: `gen0`, `gen1`, `gen2`, `large`, `pinned` or
`frozen`. `--by-method-table` lists a type once for each of its method tables,
with the method table and its module, as SOS does. With any of these, the report
also has `allObjects`: every object of the heap, or of the part, counted live,
dead and as free space between objects, and the segments or regions walked.

| SOS | DumpMiner |
|---|---|
| `dumpheap -stat` | `types --liveness all --by-method-table --top 0` |
| `dumpheap -stat -live` | `types --by-method-table --top 0` |
| `dumpheap -stat -dead` | `types --liveness dead --by-method-table --top 0` |
| `dumpheap -stat -gen gen0` and `dumpgen gen0` | `types --liveness all --generation gen0 --by-method-table --top 0` |

SOS's `-live` and `-dead` do not follow thread-static fields, and DumpMiner does:
an object that only a thread-static field keeps alive is live here and dead to
SOS. SOS can so count fewer live objects and more dead ones; live and dead
together are the same. SOS lists free space as objects of the type `Free`, which
DumpMiner counts apart, and `dumpheap -gen` prints nothing for a part of the
heap that is empty.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`type-report.schema.json`](../schemas/1.3/type-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many types; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many of the types first, most bytes first. Default: 0. |
| `--min-bytes <n>` | List only types whose objects counted take at least this many bytes. Default: 0. |
| `--name <text>` | List only types whose full name contains this text, ignoring case. |
| `--liveness live\|dead\|all` | Which objects to count. Default: `live`. |
| `--generation <part>` | Count only the objects of this part of the heap: `gen0`, `gen1`, `gen2`, `large`, `pinned` or `frozen`. |
| `--by-method-table` | One row for each method table, with its module, rather than one for each type name. |

`types` is a [page](#pages-of-a-list) of the types `--min-bytes` and `--name`
keep.

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`.

### `objects <dump> --type <name>`, `objects <dump> --min-bytes <n>`

Shows the live objects of one type, or of every type from a size on, largest
first, then by address: each object's address, type, size and the part of the
heap it is in, for `object` and `roots`. The type is its full name as `types`
lists it, such as `System.Byte[]`; objects of that name in several application
domains or load contexts are listed together, and `(unknown type)` lists the
objects whose type has no name. The objects of a type are the live objects
`types` counts, so they add up to the type's count and bytes there. A name no
live object has lists none. The report also gives the type's method tables, one
for each module or load context that defines a type of that name, as SOS's
`dumpheap -mt` takes them. `--min-bytes 85000` lists the objects of the large
object heap and any other object of that size.

`--method-table` lists the objects of one method table, as `types
--by-method-table` lists it and SOS `dumpheap -mt` takes it, rather than every
type of a name. `--liveness` and `--generation` select objects as they do for
`types`, and each object says whether it is `live`. `objects --method-table
<MT> --liveness all` lists what SOS `dumpheap -mt <MT>` lists, and `--generation
gen0` what `dumpheap -mt <MT> -gen gen0` lists.

| Option | Meaning |
|---|---|
| `--type <name>` | The full name of the type. Needed unless `--method-table` is given or `--min-bytes` is above 0. |
| `--method-table <MT>` | The method table of the objects, as `0x` and hexadecimal digits, instead of `--type`. |
| `--min-bytes <n>` | List only objects of at least this many bytes, with their headers. Default: 0. |
| `--max-bytes <n>` | List only objects of at most this many bytes, with their headers. At least `--min-bytes`. |
| `--liveness live\|dead\|all` | Which objects to list. Default: `live`. |
| `--generation <part>` | List only the objects of this part of the heap: `gen0`, `gen1`, `gen2`, `large`, `pinned` or `frozen`. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`object-list-report.schema.json`](../schemas/1.3/object-list-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many objects; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many of the largest objects first. Default: 0. |

The command keeps only the objects up to the end of the page, `--skip` plus
`--top`, however many the type has; `--top 0` keeps every one, in memory or,
when many, in a temporary file as `retained` keeps its arrays. It takes the same
DAC and symbol options as `analyze`, and exits like `retained`.

### `query <dump>`

Finds the objects of the heap by the values of their fields, or counts them by
those values: a query that comes with DumpMiner (`--ready`), one in a file
(`--file`), or one written with the other options. It lists what matches and
judges nothing. [Heap queries](heap-queries.md) describes how fields and values
are named, what counts as equal, and the answer.

```shell
dumpminer query app.dmp --type Shop.Order --where "Status = Paid" --where "Total.Amount >= 1000" --show Customer.Name
dumpminer query app.dmp --type Shop.Order --derived --group-by TenantId --group-by Status --sum Total.Amount
dumpminer query app.dmp --where "value() contains Password=" --holders
dumpminer query app.dmp --ready repeated-keys --set type=Shop.Product --set key=Id
```

| Option | Meaning |
|---|---|
| `--ready <name>` | A query that comes with DumpMiner, as `queries` lists them. |
| `--set <name=value>` | A parameter of the ready-made query. Repeat for more. |
| `--file <file>` | A query in JSON ([`heap-query.schema.json`](../schemas/1.3/heap-query.schema.json)). |
| `--type <name>` | The full name of the type whose objects to look at. Without it, the objects of every type. |
| `--derived` | Look at the objects of the types that derive from it, or implement it, too. |
| `--where <condition>` | What an object must match: a field, an operator and a value. The operators are `=`, `!=`, `<`, `<=`, `>`, `>=`, `contains`, `starts-with`, `ends-with` and `same-as`. Quote text that could be read as another value: `"Code = \"5\""`. Repeat for more; an object must match all. |
| `--ignore-case` | Compare text without regard to upper and lower case. |
| `--group-by <field>` | Count the objects by this field instead of listing them. Repeat to count by a combination. |
| `--min-count <n>` | With `--group-by`, list only values that at least this many objects share. |
| `--sum <field>` | A number to add up over the objects that match, and over each group. |
| `--order-by <field>` | What to order by, largest first: a field, `size()` by default; with `--group-by`, `count` (default), `bytes` or `sum`. |
| `--ascending` | Smallest first. |
| `--show <field>` | A field to show of each object listed. Repeat for more. |
| `--holders` | Show the fields and roots that hold the objects, directly or through collections. |
| `--liveness live\|dead\|all` | Which objects to look at. Default: `live`. |
| `--generation <part>` | Look at the objects of this part of the heap only: `gen0`, `gen1`, `gen2`, `large`, `pinned` or `frozen`. |
| `--max-length <n>` | Show at most this many characters of each text; 0 shows all. Default: 200. |
| `--save-query <file>` | Also write the query, as JSON for `--file`, to this file. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`heap-query-report.schema.json`](../schemas/1.3/heap-query-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many objects or groups; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many of the first objects or groups. Default: 0. |

`query` is a [page](#pages-of-a-list) of the objects or groups. It takes the same
DAC and symbol options as `analyze`, and exits like `retained`. A field that no
object has, or a value that means nothing for it, exits with 2 and names those
there are; no match exits with 0.

### `fields <dump> --type <name>`

Lists what a query can read of the objects of a type: the fields by the names
`query` takes, those of structs they hold too, what each holds in this dump, the
members of an enum, and the computed values that apply.

| Option | Meaning |
|---|---|
| `--type <name>` | The full name of the type, as `types` lists it. Required. |
| `--exact` | Leave out the fields that only types that derive from it have. |
| `--path <field>` | A field that references objects, as `Customer` or `Customer.Address`: list the fields of those objects. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`field-list-report.schema.json`](../schemas/1.3/field-list-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

What a field of type `object` or of a base type holds is read from the first 500
live objects of each type. It takes the same DAC and symbol options as `analyze`,
and exits like `retained`.

### `queries`

Lists the queries that come with DumpMiner, with what can be changed in each,
and the operators and computed values that any query can use; `--json` writes
them as the [query catalog](../schemas/1.3/query-catalog.schema.json). It reads
no dump.

### `handles <dump>`

Shows the GC handles of the dump, every one counted by kind, then one page of
them in the order of the runtime's handle table: each handle's address, kind
and the object it refers to, with the object's size as SOS `gchandles` prints
it (`targetSize`); for a dependent handle, the object it keeps alive
for as long as its own object lives (none once that object was let go of); for
a reference-counted handle, its count. Strong and pinned handles keep their
objects alive, and a pinned one keeps its object from moving; `roots` shows
which handles keep an object alive. The kinds are `strong`, `pinned`,
`async-pinned`, `weak-short`, `weak-long`, `dependent`, `ref-counted`,
`sized-ref`, `weak-win-rt`, `weak-interior-pointer` and `cross-reference`.

A handle is the address of one pointer-sized slot in the runtime's handle
table, and the slot holds the address of the object, which the garbage
collector rewrites when it moves the object. Each handle says where its slot
lies (`slot`): its 64 KB segment, its number in the segment and its block of 64
slots, the type byte the segment's header keeps for that block and where, the
value the slot holds, and for a dependent handle the slot of the data block that
holds the object it keeps alive. `segments` gives each segment's blocks by type.
`GCHandle.ToIntPtr` of a pinned handle is its slot's address + 1.

| Option | Meaning |
|---|---|
| `--kind <kind>` | List only handles of this kind; repeat it for several kinds. |
| `--type <name>` | List only handles whose object has this full type name. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`handle-report.schema.json`](../schemas/1.3/handle-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many handles; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many handles first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`, and with 1 and a `partial` report when a damaged dump lost a part of
the handle table (`dump-damaged`). SOS `gchandles` lists the same handles.

### `finalizer <dump>`

Shows the objects whose finalizers are still to run: how many the garbage
collector found unreachable and queued for the finalizer thread, which stay in
memory with everything they reference until their finalizers run, and how many
are registered for finalization and not queued, because they are in use or no
collection of their generation found them yet. An object whose finalizer
`GC.SuppressFinalize` turned off stays registered. The types come with both
counts, most objects first, then one page of the objects, the queued ones first
in the order the runtime's queue stores them, as SOS `finalizequeue` lists them:
the finalizer thread takes the last one first, and those with a critical
finalizer (`CriticalFinalizerObject`) after all others. Many queued objects mean the
finalizer thread falls behind or is blocked: `threads` shows what it is doing,
and rules DM0005 (a blocked finalizer thread) and DM0103 (a finalizer backlog)
report it.

Each object says where the queue holds it: its part (`large-object-heap`,
`generation2`, `generation1`, `generation0`, `ready-critical` or `ready`), its
slot and, with server GC, its heap; and a queued one its place in the order the
finalizer thread takes them (`order`, 1 for the next one). An object whose
finalizer was suppressed after it was queued is taken in its turn and skipped.
The order holds while the queue stays as it is: each object with a finalizer
made after the dump, by any thread, moves the first object of each ready part to
its end, where the thread takes it next, and a collection that finds more of
them garbage moves those in at the start of the ready part. `queues` gives each
heap's parts as they lie in memory, from one address to the next, with how
many objects each holds. On .NET 5 and later, the lines generation 0, 1 and 2
of SOS `finalizequeue` show the generation 1, generation 2 and large object
heap parts, and leave the generation 0 part out; its ready line is right.

| Option | Meaning |
|---|---|
| `--ready` | List only the objects queued for the finalizer thread. |
| `--type <name>` | List only the objects of this full type name. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`finalizer-queue-report.schema.json`](../schemas/1.3/finalizer-queue-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many objects; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many objects first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`, and with 1 and a `partial` report when a damaged dump lost a part of
the queue (`dump-damaged`). SOS `finalizequeue` counts and lists the same objects.

### `segments <dump>`

Shows the memory the garbage collector manages: whether the process ran the
workstation or the server collector, with how many heaps, and whether the heap
is made of regions (.NET 7 and later) or of segments; the segments or regions
added up by kind; and each one's heap, kind, where its objects start and end,
and the bytes it has allocated, committed and reserved. The kinds are `gen0`,
`gen1` and `gen2` for the generations of regions, `ephemeral` for the
segment of generations 0 and 1 before regions, `large` and `pinned` for the
large and pinned object heaps, and `frozen` for segments the collector never
frees, such as those of string literals. A segment is named by the address of
the runtime's description of it, as SOS `eeheap -gc` names it.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`segment-report.schema.json`](../schemas/1.3/segment-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many segments or regions; 0 lists all. Default: 0. |
| `--skip <n>` | Leave out this many segments or regions first. Default: 0. |

`segments` is a [page](#pages-of-a-list) of every segment or region; `kinds`
adds up every one of them, whichever page is listed.

It takes the same DAC and symbol options as `analyze`. The exit code is 1,
with a `failed` report, when no runtime could be opened (`no-runtime`); a
minidump lists its segments, which the runtime describes, though not their
objects. It is 1 too, with a `partial` report, when a damaged dump lost the
runtime's record of a segment or of a heap (`dump-damaged`).

### `strings <dump>`

Shows the text the heap keeps more than once: the strings counted by value, the
values whose copies beyond the first take the most bytes first. For each value,
its text (up to `--max-length` characters), its length, a hash of its
characters, how many strings hold it, their bytes, the bytes in copies beyond
the first, and the address of the first copy, for `object` and `roots`. Those
bytes are what keeping one copy would save, as a cache or `string.Intern` does.
The hash is the first 16 bytes of the SHA-256 of the string's UTF-16
characters, so the same text has the same hash in every dump; `--max-length 0`
gives only lengths and hashes. SOS `dumpheap -strings` counts the same strings
(`-live` and `-dead` as `types` says).

| Option | Meaning |
|---|---|
| `--liveness live\|dead\|all` | Which strings to count. Default: `live`. |
| `--min-count <n>` | List only values kept at least this many times; 1 lists every value. Default: 2. |
| `--max-length <n>` | Give at most this many characters of each value, from 0 to 4096. Default: 100. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`string-report.schema.json`](../schemas/1.3/string-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many values; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many values first. Default: 0. |

It takes the same DAC and symbol options as `analyze`. The exit code is 1, with
a `failed` report, when no runtime could be opened (`no-runtime`) or the dump
does not hold the heap (`heap-not-in-dump`).

### `sync-blocks <dump>`

Shows every entry of the runtime's sync block table, as SOS `syncblk -all`: its
index, the runtime's `SyncBlock` address, the object it belongs to, `monitorHeld`
as SOS prints it, the recursion count, how many threads wait, the thread that
holds the monitor (its managed and OS thread IDs and its runtime `Thread`
object), the threads in `Monitor.Wait` on the object (`pulsable`, and on 64-bit
.NET 8 to 10 which threads in `pulsableThreads`), the object's hash code, the
`System.Threading.Lock` behind the monitor on .NET 11, and its COM interop data;
and the entries that are free. SOS reads the number of threads in `Monitor.Wait`
wrong (1,000 whenever one waits up to .NET 10, 0 on .NET 11), so DumpMiner reads
the sync block's own list instead: its memory up to .NET 10, the `Lock`'s
condition on .NET 11. The hash code is known on .NET 11 and on 64-bit .NET 8 to
10 (`hashCodeKnown`). An object gets an entry when its header cannot hold what
it needs: a thread had to wait for its monitor or called `Monitor.Wait` on it,
it was locked while it had a hash code (or hashed while locked), the owner's
thread ID or the recursion outgrew the header, or native code needs data about
it (a COM wrapper, a delegate passed to native code). It keeps the entry until
it is collected. A monitor taken without contention, on an object with no hash
code, stays in the object's header and has no entry; `locks` shows the locks
threads wait for. On .NET 11 a monitor in an entry gets its
`System.Threading.Lock` only when a thread waits for it or its holder leaves it:
until then the entry has no `lock`, but still names the thread that holds it. `source` says how the table was read: through the
runtime's data access library, as SOS reads it, or its data descriptor.

| Option | Meaning |
|---|---|
| `--held-only` | List only the entries whose monitor a thread holds, as SOS `syncblk` without `-all`. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`sync-block-report.schema.json`](../schemas/1.3/sync-block-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many entries; 0 lists all. Default: 100. |
| `--skip <n>` | Leave out this many entries first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`strings`.

### `verify-heap <dump>`

Checks the managed heap for corruption, as SOS `verifyheap`: every object, free
space included, for a method table that names a type, a size that fits its
segment, a valid header and references that point to objects; and the sync
block table against the headers of the objects it names. It reports how many
objects, segments or regions and sync block entries were checked, and each
corruption with its object and type, its kind, the offset in the object and the
value read there, the part of the heap and the segment, and, for the sync
block table, the index in the header and in the table. The kinds are those of
SOS: `object-not-on-the-heap`, `object-not-pointer-aligned`,
`object-too-large`, `invalid-method-table`, `invalid-thin-lock`,
`sync-block-mismatch`, `sync-block-zero`,
`object-reference-not-pointer-aligned`, `invalid-object-reference`,
`free-object-reference`, `could-not-read-method-table`,
`could-not-read-card-table`, `could-not-read-object` and
`could-not-read-gc-desc`. Corruption comes from native or unsafe code that
writes outside its memory, a wrong interop declaration, a bug in the runtime, or
a damaged dump.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`heap-verification-report.schema.json`](../schemas/1.3/heap-verification-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many corruptions; 0 lists all. Default: 100. |
| `--skip <n>` | Leave out this many corruptions first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`strings`; corruption found is a `complete` report and exit code 0.

### `out-of-memory <dump>`

Shows, for each GC heap, the last allocation it could not make room for, as SOS
`analyzeoom`: the reason, what the garbage collector failed to get from the
operating system and how many bytes, whether it was for the large object heap,
the size asked for, the commit space available at the time and the collection
it happened in; or that no heap recorded one. The runtime records the heap only
with a failure to get memory: with failure `none`, `largeObjectHeap` is null and
the Markdown report says what the size tells (85,000 bytes or more is for the
large object heap unless the array was pinned or `GCLOHThreshold` raised that
size). For the reason `budget` the runtime records an internal budget in place
of the size asked for. The reasons are `budget`,
`cant-commit`, `cant-reserve`, `large-object-segment`, `low-memory` and
`unproductive-full-gc`; the failures `reserve-segment`, `commit-segment-begin`,
`commit-ephemeral-segment`, `grow-table` and `commit-table`, or `none`. An
`OutOfMemoryException` that no allocation on the GC heap caused, such as one
thrown by code, leaves no record: `exceptions` lists it.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`out-of-memory-report.schema.json`](../schemas/1.3/out-of-memory-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. The exit code is 1, with
a `failed` report, when no runtime could be opened (`no-runtime`); and 1, with a
`partial` report, when a damaged dump lost entries of the table (`dump-damaged`).

### `runtime <dump>`, `runtime <dump> --type <type>`

Shows what the runtime keeps of the code it loaded. Without `--type`: its
application domains (the system and shared domains where the runtime has them,
then each application domain, of which .NET has one), each with its loader
allocator, the number of modules it loaded, and the loader heaps that hold the
runtime's own data of the types and methods it loaded: method tables and
EEClasses (`high-frequency`, `low-frequency`), precode stubs a method's calls go
through until it is compiled (`fixup-precode`, `stub-precode`), virtual stub
dispatch's stubs and caches of interface calls (`indirection-cell`, `lookup`,
`resolve`, `dispatch`, `cache-entry`, `vtable`), and other stubs; then the JIT
compiler's code managers with their heaps of code. Each heap has its start, the
bytes it spans and the bytes from its start the dump holds, as SOS
`eeheap -loader` counts them, and is listed once, for the first domain whose
loader allocator has it; a domain that shares an earlier domain's loader
allocator says so and lists none.

With `--type`, by its method table (`0x…`, as `types`, `objects`, `object`
and `metadata` give it) or the full name of a loaded type as its metadata
writes it, what the type's method table holds, as SOS `dumpmt -md` and
`dumpclass` print it: its parent, module and token, base and element sizes,
its metadata's type attributes (`attributeFlags`, `dumpclass`'s Class Attributes),
whether it holds references and belongs to a collectible assembly, its method
count, its instance, static and thread-static field counts, the EEClass
(before .NET 9; from .NET 9 the runtime's data access library gives the
canonical method table in its place, which differs from the method table for
a generic type's instantiations that share code), the runtime's interface map,
the static fields with their values in each application domain (with whether
the type's static constructor ran there, and `location` null when the runtime
has not made room for the value yet), the thread-static fields with their
values on each thread that has one, and the slots of its method table: those of
its virtual table, then the methods it introduces, each with the address the
runtime calls (null before the method has one), its method descriptor, its
signature and whether the JIT compiled it (`jit`), it was precompiled
(`ready-to-run`), it is implemented in the runtime itself (`runtime`, SOS's
FCALL), the interpreter runs it (`interpreter`) or it has no native code yet
(`none`), read as SOS's `dumpmt -md` reads it. The interface map is
read from the method table where every runtime since .NET Framework 4 keeps it,
once the fields before it match what the runtime's data access library gives;
otherwise the report lists the interfaces the metadata names and says so.

The report also lays the method table out byte by byte (`layout`), as the
runtime that wrote the dump defines it, from .NET Framework 4 and .NET Core 1.0
to .NET 11: the garbage collector's descriptor in front of it, which says where
the type's objects hold references; the fixed part, each member at its offset
with its bytes and value; the flags bit by bit, each run of bits with its
meaning and its name in `methodtable.h`; and the optional members the flags
add. For a struct, `struct` gives its bytes as they lie wherever it is stored,
with no header and no method table pointer: its fields from offset 0, the
padding between and after them, and its size, from its fields as the runtime
lays a struct out, checked against the size of a boxed copy. A test checks
both against SOS `dumpmt`, `dumpvc` and `dumpobj` on the corpus's
`type-layouts` dumps.

| Option | Meaning |
|---|---|
| `--type <type>` | A type's method table, or the full name of a loaded type, such as `System.String`. Instantiations of a generic type share its name: give their method tables. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`runtime-report.schema.json`](../schemas/1.3/runtime-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. The exit code is 1,
with a `failed` report, when no runtime could be opened (`no-runtime`), or with a
`partial` report without `--type`, when a damaged dump lost a part of the lists of
the loader heaps (`dump-damaged`); 2 with
`unknown-type` when no type has its method table at the address given, or no
loaded type has the name, and with `invalid-arguments` when several loaded
types have the name.

### `whatis <dump> <value>`

Shows what an address or a metadata token is in the dump, such as an address
from a log, a native debugger or a crash report. An address can be several
things at once, listed the most specific first in `meanings`, each with a
sentence (`description`) and what the other commands take to read more of it:

| `kind` | What the address is |
|---|---|
| `object-start` | The start of an object: its type and method table. |
| `inside-object` | A place inside an object: the object, its type, the offset, and the field or array element there; or the header word in front of the object, which its size counts, at a negative offset. |
| `free`, `heap-segment` | Free space of the GC heap, or a heap segment outside every object. |
| `method-table` | A type's method table, which `runtime --type` reads. |
| `method-desc` | A method's descriptor, which `method` and `decompile` take. |
| `native-code` | A method's native code, with the offset from its start, or its cold part; or a stub the runtime keeps for the method, such as its precode, with no offset. |
| `module-image` | The image of a .NET or native module, with the offset from its base. |
| `runtime-module`, `domain`, `thread` | The runtime's record of a module, an application domain or a thread. |
| `stack` | A thread's stack. |
| `handle` | A GC handle, with the object it holds. |
| `loader-heap` | A loader heap of the runtime, where it keeps its data of the types and methods it loaded. |

A value of the form of a metadata token is also looked up as a token
(`metadata-token`) in every module whose metadata has a row at it, the
program's own modules first and at most 50; `App.dll!0x06000002` looks it up in
that module only. `member` says which table the token is in, and the meaning
gives what that row holds:

| Token | `member` | What the meaning gives |
|---|---|---|
| `0x02…`, `0x04…`, `0x06…` | `type`, `field`, `method` | The definition, with its method table or method descriptor when the runtime loaded it. |
| `0x01…` | `type-reference` | The type, its resolution scope, and in `links` its definition in the module that defines it, through each type forwarder on the way. |
| `0x1b…` | `type-specification` | The type its signature builds, such as a generic instantiation, and the generic type's definition. |
| `0x0a…` | `member-reference` | The field or method as the IL names it, and its definition. |
| `0x2b…` | `method-specification` | The generic method's instantiation, and the method's definition. |
| `0x11…` | `standalone-signature` | A local variables' signature decoded (`locals`, as IL assembly declares them), or a call site's. |
| `0x70…` | `user-string` | The string literal (`text`), which `ldstr` loads; only at the start of a string. |
| `0x08…`, `0x17…`, `0x14…` | `parameter`, `property`, `event` | The parameter, property or event, and the methods and types it links. |
| `0x1a…`, `0x23…`, `0x27…` | `module-reference`, `assembly-reference`, `exported-type` | The module a P/Invoke imports from, the assembly referenced and whether the dump loaded it, or the type an assembly forwards. |

A signature also comes as its bytes as the metadata stores them (`blob`, in
hexadecimal), and `links` lead to what the row names, each as a value
`whatis` takes. A token no row is at says so in `notes`.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`whatis-report.schema.json`](../schemas/1.3/whatis-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. The exit code is 1,
with a `failed` report, when no runtime could be opened (`no-runtime`), and 2
with `invalid-arguments` when the value is neither an address nor a token, or
names a module the dump does not have. A value nothing of the dump is at gives
a report with no meanings.

A value is named as a method table only when it is in one of the runtime's
loader heaps, and as a method descriptor only when the method table its chunk
names is one; the descriptor of a dynamic method (`DynamicMethod`, a compiled
LINQ expression) is not named, since the runtime may have freed it. Reading
anything else as one of the runtime's records can crash its data access
library, as it crashes SOS's `dumpmt` and `dumpmd`.

### `read <dump> <address>`

Shows a range of the process's memory, as WinDbg's `db`, `dw`, `dd`, `dq` and
`dps` print it: rows of values, each row's bytes as ASCII, or one pointer a row
with what it points to. Every pointer that something of the dump is at is named
as `whatis` names it, once, in `symbols`: an object or a field inside one, a
method table or descriptor, a method's native code with the offset into it, a
module's image, a thread's stack, a GC handle or a loader heap. `meanings` says
what the first address is.

A byte the dump does not hold is never shown as zero: its value is `null`, its
ASCII `?`, and the Markdown shows `??`. `unreadable` lists each such part of the
range with why (`reason`):

| `reason` | Why the dump does not hold the bytes |
|---|---|
| `not-saved` | The process had memory here, such as a module's image or a mapped file, but the dump did not save it. A heap dump keeps only the parts of module images that the runtime's data access library reads; the module's file holds the rest. |
| `not-mapped` | The process had no memory here, or had only reserved the addresses. |
| `not-described` | The dump holds no bytes here and describes no memory of the process here, so whether the process had any is not known. |

| Option | Meaning |
|---|---|
| `--length <n>` | Bytes to read, from 1 to 65,536 (64 KiB), rounded up to whole values of `--unit`. Default: 128. |
| `--unit bytes\|words\|dwords\|qwords\|pointers` | Show the bytes as bytes with ASCII (`db`), 2-byte words (`dw`), 4-byte double words (`dd`), 8-byte quad words (`dq`), or pointers of the process's size, one a row with what each points to (`dps`). Default: `bytes`. |
| `--save <file>` | Also write the bytes read to this new file, exactly as the process held them. A file is never replaced. |
| `--fill-unreadable` | With `--save`, write zeros for the bytes the dump does not hold; `saved.filledBytes` counts them. Without it, a range the dump does not hold whole is not saved. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`memory-read-report.schema.json`](../schemas/1.3/memory-read-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. The bytes are read
without a runtime; only naming them needs one, so the exit code is 1, with a
`partial` report and `no-runtime`, when no runtime could be opened. It is 2
with `invalid-arguments` for an address or length out of range, and for a
range to save that the dump does not hold whole without `--fill-unreadable`;
and 2 with `output-not-writable` when the `--save` file exists or cannot be
written.

#### Where DumpMiner and SOS differ

The CLI tests compare the values with SOS's `db`, `dw`, `dd`, `dq` and `dp`, as
`dotnet-dump analyze` prints them, on every corpus dump, and each method a
pointer is named after with `ip2md`, and each module image with `lm`:

- SOS reads the pages of a module's image that a dump lacks from the module's
  file on disk; DumpMiner reports them as `not-saved`, since the file may not
  be the one the process loaded.
- `dotnet-dump` has no `dps`: `dp` prints the pointers without names.
- On Linux a .NET module is mapped twice: once as its file, which `lm` lists,
  and once as the runtime lays it out to run, which `modules` lists and where
  ready-to-run code returns to. A pointer into either is named after the
  module.

### `exceptions <dump>`

Shows the exception objects on the heap, also those no rule reports: every one
counted by type, then one page of them, those threads are throwing first, then
live ones, then garbage ones, each by address. Each comes with its type,
message, HRESULT, the thread throwing it, its throw site (the innermost frame of
the stack it was thrown through), the number of frames of that stack, and the
address of its inner exception; `object` shows one whole. `keptThrowSite` names
the method that threw it first when .NET keeps that part of the stack as text, as
.NET 11 does for the exception of a static constructor. The runtime allocates
an `OutOfMemoryException`, a `StackOverflowException` and an
`ExecutionEngineException` when it starts, so that it can throw them when it
cannot allocate: every dump lists them, live and never thrown. The first call
walks the heap.

| Option | Meaning |
|---|---|
| `--live` | List only the exceptions that are still in use. |
| `--type <name>` | List only the exceptions of this full type name. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`exception-list-report.schema.json`](../schemas/1.3/exception-list-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many exceptions; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many exceptions first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`. SOS `pe` shows the same type, message, HRESULT, inner exception and
frames for each. Its instruction pointers are the addresses the runtime
recorded; the throw site's here is, as ClrMD reads it, one byte lower when the
runtime recorded a call's return address, so that it is always in the frame's
own method.

#### Where DumpMiner and SOS differ

The CLI tests compare these lists with SOS, as `dotnet-dump analyze` prints
them, on every corpus dump of .NET on Linux and Windows. Two differences are
expected:

- SOS's `dumpheap -live` and `gcroot` miss thread-static roots on .NET 9 and
  later, so an object only a `[ThreadStatic]` field keeps alive is live to
  DumpMiner and garbage to SOS.
- An instruction pointer of an exception's stack can be one byte lower than
  `pe` prints, as said above.

### `threadpool <dump>`

Shows the thread pool, as SOS's `threadpool -wi` prints it: the runtime's
counters (workers total, running and idle, the minimum and maximum number of
workers, and the processor use the pool last measured), the pool's threads with
what each does (`worker`, `gate`, `wait`, `io-completion`, `io-poller`), its
queues (high priority, global, low priority, assignable, and each worker's local
queue with the worker that owns it), every queued work item grouped by the
method it will run, and one page of the items in queue order. Each item comes
with its address, type, queue, what it runs (`callback`: a delegate it calls,
`task`, `async-method`: an async method's state machine box resumed by its
`MoveNext`, or a runtime-async call with the method it resumes first,
`continuation`, or `work-item`: its own `Execute`), the method, the
delegate, the object it runs on and the state it passes. A method that was never
called before the dump, such as a fresh `IThreadPoolWorkItem.Execute`, is found
among its type's slots, as SOS's `dumpmt -md` lists them.

| Option | Meaning |
|---|---|
| `--queue <queue>` | List only the work items of this queue: `high-priority`, `global`, `low-priority`, `assignable`, `local`. |
| `--callback <method>` | List only the work items that will run this method, as `Namespace.Type.Method`, as the report names it. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`threadpool-report.schema.json`](../schemas/1.3/threadpool-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many work items; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many work items first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`. The counters are null when the pool never started a thread (SOS:
"Failed to obtain ThreadPool data."). The queues are objects on the heap: a dump
without the heap, and .NET Framework, whose queues this version does not read,
list the counters and threads only, with status `partial`. A damaged dump that lost a
part of the queues lists the rest, `partial` too (`dump-damaged`). SOS's `threadpool -wi`
prints every item as `[Global]`; DumpMiner names the queue that holds it, and
the worker that owns a local queue. A worker that exited leaves its local queue
listed until the finalizer of its thread-local state moves the queue's items to
the high priority queue; such a queue has no owner, and `exitedOwner` gives the
managed ID of the worker that made it.

### `timers <dump>`

Shows the timers in the runtime's timer queues that have not been disposed, as
SOS's `timerinfo` prints them: every runtime timer (`TimerQueueTimer`) with its
queue and list (`short-timers`, `long-timers`; SOS: `(S)`, `(L)`), when it fires
(`dueTime`, milliseconds from when it was last set, as SOS prints it after `@`),
how often (`period`; null for a timer that fires once, SOS: `every ------ ms`),
the method it calls, the delegate, its target and its state, and what it is: a
`System.Threading.Timer` (`timer`), a `System.Timers.Timer` (`timers-timer`, with
the handlers of its `Elapsed` event), a `PeriodicTimer`, a `Task.Delay`, or a
`CancellationTokenSource` timeout (`cancel-after`). All timers are grouped by
kind and method, a `System.Timers.Timer` by its first `Elapsed` handler, with the
period they share.

| Option | Meaning |
|---|---|
| `--kind <kind>` | List only timers of this kind: `timer`, `timers-timer`, `periodic-timer`, `task-delay`, `cancel-after`. |
| `--callback <method>` | List only the timers that call this method, as the report names it. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`timer-report.schema.json`](../schemas/1.3/timer-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many timers; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many timers first. Default: 0. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`. SOS names a timer's callback only when it runs on an object; DumpMiner
names static ones too.

### `async <dump>`

Shows the async calls of a dump, as SOS's `dumpasync` prints them: every task on
the heap that has not completed, joined into chains, each from a task that
continues no other to the tasks that continue it, and on to the outermost call.
Each frame comes with its address, method table and type; for an async method's
state machine box, the state machine type and its `<>1__state` (SOS: the number
in parentheses), the awaiter it is suspended at (SOS: `<< Awaiting: >>`) and
what that holds; for every task, its status and state flags decoded
(`m_stateFlags`), and whether a root reaches it. A chain also ends at a thread
that blocks on its task in `Task.Wait`, `.Result` or `GetAwaiter().GetResult()`
(`blocking-wait`, with the thread that waits). A task that several
frames continue, such as the task of `Task.WhenAll`, is listed under each, as
SOS lists it, with `repeated` after its first listing. Chains are numbered as
`dumpasync --tasks` numbers them, by the address of the object they start at, and
listed with the most frames first. Calls that await each other in a circle have
none that the chain starts at, and SOS lists neither them nor what awaits them:
`async` starts their chain at one of them, lists that one again where the circle
closes (`repeated`), and numbers such chains after the others. Where a chain
leads into a circle, as when two calls await each other with a time limit,
`dumpasync` goes round it without end, and `async` once. Every async method with calls in progress is
counted by state. The first call walks the heap and marks what roots reach.

.NET 11 can run an async method without a state machine (runtime async), as its
own libraries and ASP.NET Core do. While such a call waits, the runtime keeps one
object for each of its suspended methods, with that method's locals. The chain
goes through them: how the call awaits (`runtime-async-continuation`, with what it
awaits and the call's task), its methods, innermost first
(`runtime-async-method`, with the method's name and the number the runtime gave
the await as `state`), then its task (`runtime-async`, with the name of the
outermost method), and on to what awaits that task. So one chain runs from a
socket through `HttpClient` and the program's methods to the server's connection.
SOS ends its chain at the first of these and starts another at the call's task,
so in such a dump its numbers differ. The runtime also suspends a method that is
not async when an async one awaits it, such as one that returns another call's
`Task<T>` as a `Task`: the chain lists it in its place, but `methods` counts async
methods only, as it does with state machines. A method's name comes from the
address of its await, which for precompiled code is in the module's file: when
neither the dump nor this machine has the file, the method has no name, and a note
says how many. A call that was running, not waiting, has its methods on a thread's stack
only. A call that awaits a `ValueTask` with no task behind it, such as a read of a
socket or a channel, starts its own chain, in either form.

SOS does not say whether a call can still go on, and a call that waits forever
looks like one that waits for a reply: both are live and suspended at an await.
`async` says it, with the checks of rule DM0010 (async hang), for every live call,
not only those the rule reports. Each method counts its live calls by verdict
(`waits`), each live call has one (`wait`), and a chain that waits for something
only one party can complete (a `TaskCompletionSource`'s task, a `SemaphoreSlim`
wait, a task never started, or the source of a `ValueTask`), or for itself
(`circle`), says what it is, its
verdict and the root that first reaches it, through which it can still be
completed (`wait.reachedFrom`):

| Verdict | Meaning |
|---|---|
| `hung` | Nothing but calls that wait reaches what they wait for, so no code can complete it, or the calls await each other in a circle, or they keep an application from starting while they wait for it to have started: they wait forever. |
| `unheld-lock` | A `SemaphoreSlim` that a field keeps as a lock (`wait.field`), which no call or thread that can still run holds. |
| `unread-channel` | A full channel (`wait.field`), to which they wait to write and which no async call, thread or timer that can still run reads. |
| `only-static-fields` | A source that at least 10 calls share, as a gate, which only the program's static fields reach: it ends only if code that reads them completes it. |
| `not-checked` | The checks do not follow what it waits for (a timer, `Task.WhenAny`, `WaitAsync`), cannot tell whether the source of a `ValueTask` that nothing else reaches has completed, or could not read the code that releases a lock; or only methods of .NET wait, none of the program. |
| `can-end` | Code that does not wait reaches what it waits for. |

A call that waits for several tasks, as through `Task.WhenAll`, takes the
gravest verdict of theirs. On .NET Framework the verdicts are left out, as the
notes say: its async calls resume through objects the checks do not follow.

| Option | Meaning |
|---|---|
| `--method <method>` | List only chains with a call of this async method, as `Namespace.Type.Method`. |
| `--address <address>` | List only the chain with the task, box or suspended runtime-async method at this address. |
| `--tasks` | Also list chains with no async method call, as `dumpasync --tasks` does. |
| `--garbage` | List only chains that no root reaches, which nothing can resume. |
| `--wait <verdict>` | List only chains with a call of this verdict: `hung`, `unheld-lock`, `unread-channel`, `only-static-fields`, `not-checked` or `can-end`. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`async-report.schema.json`](../schemas/1.3/async-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--top <n>` | List at most this many chains; 0 lists all. Default: 50. |
| `--skip <n>` | Leave out this many chains first. Default: 0. |
| `--frames <n>` | List at most this many frames of each chain; 0 lists all. Default: 100. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`. The CLI tests compare `threadpool`, `timers` and `async --tasks` with
SOS's `threadpool -wi`, `timerinfo` and `dumpasync --tasks`, as `dotnet-dump
analyze` prints them, on every corpus dump of .NET: the same counters and work
items, the same timers, and the same chains, frame by frame, those of circles left out; a chain that goes on
through runtime-async calls is compared in the pieces SOS prints.

### `reproduce <dump>`

Runs the program's own frames of a dump's exception again, each with the
arguments, objects and static fields the dump holds, and tells whether a rerun
throws the dump's exception again: the same class and message, from the same
frames, at the same IL offset where the frame's code is unoptimized (optimized
code maps its instructions to IL offsets only roughly). Frames run innermost first, until one throws it
again; with `--fixed`, every frame runs, and each one that reproduces runs again
with the fixed build, so that a fix in a caller shows too.

The exception is the one of the thread the crash record names, else of the first
thread that has one (`--thread` picks another). Unoptimized code (tier 0, or a
module built for debugging) keeps each argument in its home on the stack, so
every argument can be read. In optimized code, one can be read only where the
JIT compiler recorded its location, and callees are inlined, which then have no
frame of their own. For an argument of a class that could not be read, the
objects of that class that the stack refers to between the innermost frame and
the frame's caller are candidates, nearest first; where none is there and the
heap has at most 20 objects of the class, those are. The frame then runs with
choices of candidates, nearest first, at most 32 of them, until one throws the
dump's exception again; the report marks each argument it guessed, with the
object's address. A guess can be wrong: another object may throw the same
exception. An argument of a struct or primitive type that could not be read has
no candidates, so its frame does not run; nor does a frame of an inlined method,
whose caller runs in its place. The report gives each frame's code tier and
which of its arguments were read, and says why a frame did not run: its
arguments could not be read, it is no longer on the stack (as for an `async
void` method whose exception is rethrown on another stack), or the dump's build
of its assembly was not found.

Code from a dump runs only in a sandbox: on Linux, an unprivileged user
namespace with no network, its own process IDs, IPC and host name, and a new
root file system that holds only the system's programs, libraries and settings
(`/usr`, `/etc` and the like), the .NET runtime, DumpMiner, the program's build
and an empty temporary folder, the only one it may write; everything else, such
as home folders, `/tmp` and the sockets of services under `/run`, is not there.
The code runs with no capabilities, so it cannot change its mounts, and with a
new kernel session keyring; it gets an environment of only what the runtime
needs, a time limit and a managed heap of at most 2 GiB. The clock is the real
one. On Windows, each rerun runs in a new app container with no capabilities:
no network, not even this machine's loopback, and none of the user's files,
registry keys or processes. It reads what every app container may, such as the
Windows and program files folders, and the folders granted to it for the run
(the .NET runtime, DumpMiner and the program's build where every app container
may not already read them, and the temporary folder, the only one it may
write); the grants are taken back and the container deleted after the run. A
job object ends it at the time limit or when DumpMiner ends, limits its memory
to 4 GiB and, with the process creation policy, lets it start no other process.
`--program` and `--fixed` must name the build's own folder: a home, temporary
or system folder is refused, as the sandbox never shows one. Where no sandbox
can be made (macOS in this version, or Linux where unprivileged user namespaces
are restricted, as Ubuntu restricts them from 23.10), the frames are read but
not run, and the report says why. On Ubuntu,
`sudo sysctl -w kernel.apparmor_restrict_unprivileged_userns=0` lifts the
restriction for every program until the next restart; an AppArmor profile that
allows `userns` for `unshare` lifts it for that program alone.

The reruns load the dump's own build of the program: the same build of each
assembly found on this machine, else the image the dump holds. Another build is
never loaded in its place; `--program` names one to run instead. The runtime's
own libraries come from the runtime DumpMiner runs on; where its version is not
the dump's, only the program's own frames of a rerun's exception are compared.
What cannot be rebuilt as the dump holds it, such as operating system handles
and addresses of the dumped process, is set to null or zero and listed in the
report's notes, the addresses in one note that names their types. A rerun that depends on time, on other threads or on resources
of the dumped process, such as an `OutOfMemoryException`, may not throw again.

| Option | Meaning |
|---|---|
| `--thread <id>` | Run the exception of the thread with this managed ID. |
| `--program <folder>` | Folder with the program's files, read as for `analyze`, whose build is also the one to run instead of the dump's own. |
| `--fixed <folder>` | Run each frame that throws the dump's exception again with this build too, and say whether it still throws. |
| `--frame <n>` | Run only this frame, by its position in the exception's stack trace (0 is the innermost). |
| `--time-limit <seconds>` | How long each rerun may take. Default: 20. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`reproduce-report.schema.json`](../schemas/1.3/reproduce-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`, and exits like
`retained`: 0 when frames were run, whether or not one reproduced.

### `object <dump> <address>`

Shows one object of the heap: its type, its size, the part of the heap it is in,
its type's method table, the module that defines the type and the type's
metadata token (`0x02...`; none for an array), its header, and

- for an object that is neither an array nor a string, its fields, those of its
  base types included, each with its offset from the start of the object, its
  metadata token (`0x04...`), its declared `type` and that type's method table
  (`typeMethodTable`, as `dumpobj` prints it in `MT`; both null for a reference
  of a generic type), and, for a property's backing field and for a parameter
  of a primary constructor, which are named after the property and the parameter,
  the name as metadata stores it (`storedName`, such as
  `<Balance>k__BackingField`, `Balance@` in F#, or `<name>P`, as `dumpobj`
  prints it): a number, Boolean, character, enum or pointer as its value (an
  enum also by its member's name), a reference as the address and type of the object it references, and a
  struct held inline as its own fields, `field.inner`, through three structs
  held in one another. `structs` lists each field that holds such a struct,
  outermost first: its name, `storedName`, offset and token as for a field, the
  struct's `type`, its method table (`typeMethodTable`), the module that defines
  it (`typeModule`, where the tokens of its fields are) and the struct's
  `address`, as `dumpobj` prints it in `Value`, to read it with
  `dumpvc <typeMethodTable> <address>`; `type` and `typeMethodTable` are null
  for a generic struct. A struct
  that is not listed as its fields is listed whole, `kind: struct`, with a
  `structNote` that says why: `no-fields` (its type has none, as the
  `VoidTaskResult` of a `Task` that returns nothing), `too-deep` (it lies inside
  three other structs, `a.b.c.d`), or `type-not-described` (the dump does not
  describe its type);
- for an array, its elements, in storage order, as a
  [list](#pages-of-a-list) whose `total` is the array's length; an element of
  an array of structs as its fields, none for a struct with no fields, or with a
  `structNote` that says why they were not read: `type-not-described`, or
  `not-located` when the runtime does not say where the elements start;
- for a string, its text;
- for an exception, also its type, message, HRESULT, the stack it was thrown
  through, with the part of it that .NET keeps as text, and its inner exceptions,
  of an `AggregateException` the first and how many there are. An exception that was
  never thrown, such as
  the three the runtime preallocates, has no stack;
- for a delegate, also the methods it calls, in the order it calls them (a
  multicast delegate, such as an event with several subscribers, calls one per
  entry of its invocation list): `invocations`, a [list](#pages-of-a-list)
  whose `total` is the number of methods it calls, with for each `index` the
  `delegate` that holds the method (the delegate itself, or the entry of the
  list), the `method` (name, signature, module, metadata token and method
  descriptor), `isStatic`, and the `target`, the object the delegate holds in
  its `_target` field. An instance method is called on its target, or, with no
  target, on the object each call passes first. A static method with a target is
  bound to it as its first argument, as the extension method `Enumerable.Take`
  is bound to the sequence it extends. `isStatic` is null when the dump does not
  say, as for a method that is not named and for one the runtime made, which has
  no metadata. A method that is not named has `method: null` and a `methodNote`
  that says why: `dynamic-method`, a method emitted at run time, as by
  `Expression.Compile`, with the `dynamicMethod` the delegate records (its
  address, its type and the name the program gave it, such as
  `lambda_method1`); `native-function`, a delegate made for a function pointer,
  as by `Marshal.GetDelegateForFunctionPointer`, which calls the native function
  at `nativeFunction` through a stub the runtime made; `not-named`, when the
  runtime names no method at the code the delegate's `_methodPtr` and
  `_methodPtrAux` fields point to, as for a stub a heap dump lacks, and the
  delegate records no method; or `entry-not-read`, an entry of the invocation
  list that the dump does not hold. The Markdown report gives each method's
  name and module, `static` for a static one, and its target: the object it is
  called on, or the object a static method is bound to as its first argument.

The header is the 32-bit word the runtime keeps in front of the object, as
`0x` and 8 digits, decoded:

| `header` property | Meaning |
|---|---|
| `content` | `empty`, `thin-lock` (a monitor held without a sync block), `hash-code`, or `sync-block` (an index into the runtime's sync block table, whose entry holds the monitor, the hash code or interop data). |
| `hashCode` | The value `RuntimeHelpers.GetHashCode` returns, when the header or the sync block holds one. |
| `hashCodeKnown` | `false` when the object has a sync block whose hash code DumpMiner cannot read: on .NET Framework, .NET before 8 and 32-bit .NET 8 to 10. |
| `syncBlockIndex` | The sync block's index, as SOS `syncblk` prints it. |
| `syncBlock` | The entry of the sync block table at that index, as `sync-blocks` lists it: holder, recursion, the threads waiting to take the monitor and in `Monitor.Wait`, hash code, `Lock` and interop data. An entry that is free or another object's means the header word is damaged. |
| `finalizerSuppressed` | `GC.SuppressFinalize` was called on the object (and not undone by `GC.ReRegisterForFinalize`): its finalizer will not run. Always `false` for a string whose header keeps `stringChars`, which reuses that bit. |
| `stringChars` | For a string on .NET Framework or .NET Core up to 3.1, what the runtime noted of its characters in bits 31-30: `undetermined`, `high-chars` (a character from 0x80 up), `fast-ops` (only characters below 0x80, none that sorts specially) or `special-sort`. Null otherwise. |
| `monitor` | The thread that holds the object's monitor (`lock`, `Monitor.Enter`): its managed thread ID, the thread, how many times it entered without leaving (`acquisitions`, 1 for once), and on .NET 11 the `System.Threading.Lock` that implements a monitor that outgrew the header. Null when no thread holds it. |

`layout` says where each part of the object lies in memory, from the header
slot in front of it, as the memory layout of the desktop app draws it. Each of
its `parts` has an `offset` from the object's address (negative for the
header), a `size` in bytes and a `kind`: `header-padding` (on 64-bit, the 4
bytes of the header slot that the header word leaves unused), `header-word`,
`method-table`, `field` (named as in `fields`, so a struct held inline is each of
its fields, `Balance._flags`), `unlisted-struct` (a struct whose fields are not
listed, up to the next field), `padding` (bytes nothing uses), for an array
`array-length`, `array-bounds` (a multidimensional array's lengths, then its
lower bounds; `count` is its rank) and `elements` (`count` of them), and for a
string `string-length`, `characters` (`count` of them, UTF-16) and `terminator`.
`pointerSize` is 4 or 8, `boxed` says that the object is a boxed struct, and
`headerWord` says where the runtime keeps a thin lock in the header word:
`wide` for .NET 7.0.11, 8.0 and later (the owner's managed thread ID in bits
0-15, the recursion level in bits 16-21), `narrow` for .NET Core 3.0 to .NET
7.0.10 and the .NET 8 previews (bits 0-9 and 10-15), and
`narrow-with-app-domain` for .NET Framework and .NET Core up to 2.2, which also
keep an app domain index in bits 16-26. `bytes` are the object's bytes
from the header slot, as hexadecimal, at most 512 of them; null when the dump
lacks them. The corpus tests check on every dump that the parts cover each
object's bytes once, in order, that the fields are where `fields` puts them,
and that `bytes` are the bytes the dump holds there.

With `--retained`, the report also says what the object keeps alive by itself:
the bytes and the number of objects the garbage collector would free if nothing
referenced it, and what keeps it alive: the nearest object that every path from a
root passes through (`dominator`, freeing it frees this object), or, when no
object does, the root that alone keeps it alive, or `multiple` when several roots
do. An object no root reaches is `live: false` and retains nothing. This walks
the whole heap and computes its dominator tree, as [`retained`](#retained-dump)
does, so it takes as long. Follow `dominator` with `object --retained` to walk
up to what holds the memory.

`--save <file>` also writes the object to a new file, and the report's `saved`
says what was written and how many bytes. A string is written as its text, in
UTF-8 (half of a surrogate pair becomes U+FFFD), and an array of numbers,
characters or Booleans as its elements, as the process stored them, which saves
a buffer, an image or a message the program held. Any other object is written as
the heap stores it: its header word, its method table pointer and the rest of it,
as many bytes as its size. `--raw` writes strings and arrays that way too. A file
is never replaced: a file that exists is `output-not-writable`, and so is one
that cannot be written whole, which is then removed.

```sh
dumpminer object app.dmp 0x7f3a2c4e1000 --save payload.bin
```

The CLI tests compare objects with SOS on every corpus dump of .NET: the method
table, size, type token, module file and each instance field's token and offset
with `dumpmt` and `dumpobj`, and each held monitor's sync block index, owner's OS
thread and entry count with `syncblk`. SOS's `dumpobj` prints a thin lock's
extra entries with the .NET Framework's layout, so it can say 0 where DumpMiner,
reading the header as the runtime writes it, says 3 acquisitions. They also
compare the target and method descriptor of each method a delegate calls with
`dumpdelegate`, on dumps of .NET 10: `dumpdelegate` lists a multicast delegate's
methods last first, prints none for the delegates of .NET 11, whose invocation
list moved to other fields, prints `(unknown)` for a method it cannot name, as
when a heap dump of Windows lacks the stub a delegate calls through, and crashes
on a delegate to a dynamic method.

The address is where the object starts, `0x` and hexadecimal digits, as
`objects`, findings, evidence and other objects' fields give it. An address inside an object,
in free space or outside the heap is the error `unknown-object`. The object
does not have to be live: `object` reads what is at the address, and
[`retained`](#retained-dump) measures what is live.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`object-report.schema.json`](../schemas/1.3/object-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--max-elements <n>` | Show at most this many elements of an array, or methods of a delegate; 0 shows all. Default: 100. |
| `--element-offset <n>` | Start at this element of an array, or method of a delegate. Default: 0. |
| `--max-text <n>` | Show at most this many characters of a string; 0 shows all. Default: 1024. |
| `--retained` | Also measure what the object keeps alive and what keeps it alive. Walks the whole heap. |
| `--save <file>` | Also write the object to this new file: a string's text, an array's elements, or the object as the heap stores it. |
| `--raw` | With `--save`, write strings and arrays as the heap stores them too. |

The report shows the process's data as it is, strings and arrays included,
because the person who runs the command reads it; the MCP server withholds them
by default ([Privacy](mcp.md#privacy-and-untrusted-data)). In Markdown, control
characters and characters that reorder text are written as `U+XXXX`, so that a
string cannot act on the terminal. Memory a dump leaves out because the process
never wrote it, as macOS dumps do, reads as zeros, which is what it held.

It takes the same DAC and symbol options as `analyze`. It exits with 0; with 1
and a report whose status says why when the heap could not be read (for example
`failed` with `heap-not-in-dump` for a minidump) or another runtime could not be
opened; and with 2 for `unknown-object`, an address that is not `0x` and 1 to
16 hexadecimal digits, or a `--save` file that exists or cannot be written
(`output-not-writable`).

### `compare-objects <dump> <left> <right>`

Compares two objects of the heap, and says whether they have the same type (the
same method table), what was compared, whether it is equal, and how many
fields, elements or characters differ (`differences`) or could not be compared
(`notCompared`, because the dump lacks their memory or a field is a struct
whose fields are not listed, as `object` shows it). Two values are equal when their bytes
are: a reference when it is to the same object, a number when it has the same
bits.

- Two objects that are neither arrays nor strings compare by their fields,
  matched by name (and declaring type, for a field a base type hides), side by
  side as `object` lists them, each with `equal`. Their types can differ; a field
  only one of them has is not equal.
- Two arrays of one type, or two arrays of references, compare element by
  element, every element of both. The report lists the elements that differ, and
  each index only one array has, from `--element-offset` on, at most
  `--max-elements` of them: `elements` is a [page](#pages-of-a-list) of them
  all, and `nextElement` the index where the next ones start.
- Two strings compare by their characters. The report gives their lengths and
  the index where they first differ, never their text.
- Objects of other kinds, such as a string and an array, are not compared:
  `compared` is `none`.

```sh
dumpminer compare-objects app.dmp 0x7f3a29c0b088 0x7f3a29c0c100
```

The addresses are as for [`object`](#object-dump-address), and both objects must
be in the dump; one can be compared with itself. The corpus tests check every
comparison against the values the `object` report and ClrMD read: each field's
value or reference, each element of the largest byte and object arrays, and
each character of the longest strings.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`object-comparison.schema.json`](../schemas/1.3/object-comparison.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--max-elements <n>` | List at most this many elements that differ between two arrays; 0 lists all. Every element is compared. Default: 100. |
| `--element-offset <n>` | List the elements that differ from this index on. Default: 0. |

It takes the same DAC and symbol options as `analyze` and exits as `object`
does: 2 for `unknown-object` or an address that is not `0x` and 1 to 16
hexadecimal digits.

### `method <dump> <address>`

Shows one managed method of the dump:

- the method: its name, signature, module, metadata token and method descriptor;
- how the code that ran was made: by the JIT compiler, ahead of time (ReadyToRun
  on .NET, NGen on .NET Framework), or not at all;
- where its native code is: the hot part, and a cold part when the compiler
  split it;
- its IL as IL assembly writes it, with the names of the methods, fields, types
  and strings its instructions use, the maximum stack depth, whether locals start
  zeroed, the local variables with their types, and the exception handling
  clauses (catch, filter, finally, fault) with their protected and handler ranges;
  in Markdown, the listing opens and closes each protected block, filter and
  handler (`.try {`, `}  // end .try`) as `ildasm` does;
- the method body as the module stores it: the header (`header`: tiny or fat,
  its bytes and flags), each instruction's bytes, each clause's bytes, small or
  fat, with its flags and class token, and the bytes of the local variables'
  signature and of each local in it;
- which native code each IL offset became, with the prolog, the epilogs and
  code for no IL offset marked, from the runtime's debug information;
- its native code as x64 or x86 instructions in MASM syntax, each call or jump
  out of the method with what it reaches: a method, also when the call goes
  through a precode or call counting stub (`throughStub`), or a JIT helper. In
  Markdown, a comment line marks where the code of each IL offset starts;
- what the runtime records of the native code, as SOS's `codeheader`, `dumpmd`
  and `ehinfo` print it: the code's header (`codeHeader`: what made the code,
  where its GC information is, and where that information lets the runtime stop
  the code for a garbage collection, as SOS's `gcinfo` prints it: the safe points,
  the return addresses of calls, and the ranges compiled to be interruptible,
  `stopPoints`, read for x64 and Arm64 code; `stopPointsNote` says why they were
  not read), every version of native code that tiered
  compilation and on-stack replacement made (`codeVersions`, oldest first, where
  `dumpmd` prints the first one last: each one's tier, which is the code the
  runtime calls now, and which holds the address given),
  and the exception handling clauses as the JIT compiler laid them out in native
  code (`nativeExceptionClauses`). These clauses include those of methods the
  compiler inlined, which the method's own IL lacks, and copies of clauses for
  code compiled apart (`duplicate`): a handler compiled as a funclet, or a
  `finally` copied into the protected code. `ilClause` names the IL clause a
  native clause was compiled from, by its index, when the IL-to-native map shows
  it; a `fault` can come from a `finally` that the compiler copied into every way
  out of its protected code, and kept for an exception only.

The address is the method descriptor (`methodDesc` of a method reference) or any
address in the method's native code, such as a frame's `instructionPointer` in
`threads` or in a finding's evidence. `foundBy` says which it was. An address
that is neither is the error `unknown-method`. `codeNote` says why `code` is
empty, or why it does not hold the address given: a frame can run an earlier
version of the method's code than the one the runtime records, after tiered
compilation or on-stack replacement compiled the method again. The IL-to-native
map is given only when it is of the code in `code`; `ilToNativeNote` says why it
is empty otherwise. The runtime's records are read through a second instance of
its data access library, for 64-bit processes of .NET 5 or later; for other
dumps `codeHeaderNote`, `codeVersionsNote` and `nativeExceptionClausesNote` say
why they are null.

The IL is the IL the runtime compiles the method from. A CLR profiler can give a
method a new body with `ICorProfilerInfo::SetILFunctionBody`, or ask for a new
version with ReJIT; the runtime's data access library says where that IL is, and
it is read from the dump. `il.origin` says whose IL it is (`module`, `profiler`
or `rejit`, with `il.rejitId`), and `moduleIL` holds the IL the module defines
for comparison. A ReJIT version without IL of its own runs the module's IL,
and `il.originNote` says so; when `moduleIL` is null beside a profiler's body,
as when neither the dump nor a file of the same build holds it, `il.originNote`
says why. Where the library cannot be used, as for the .NET Framework,
`il.origin` is null and `il.originNote` says why. A profiler also adds the
references and strings its IL uses to the module's metadata while the process
runs; on .NET 11 and later that metadata is rebuilt from the runtime's own copy
in the dump, so the tokens a profiler added are named (`il.metadataChange`
`read`); when that copy cannot be read, `il.metadataChange` is `unread`, and
before .NET 11, which does not describe it, null; `il.metadataNote` says why.
When the dump lacks it, as a Windows heap dump lacks module images, the same build
of the module is used: the file on this machine, the program's folder
(`--program`), the symbol cache, or a symbol server for files of the runtime (see
[Dump access](dump-access.md)); `il.source` says which. When
the dump lacks even where the IL is, as a heap dump can for a method that never
ran, the method's metadata gives it, and `il.address` is where the runtime reads
it from the module's image. The names come from the module's metadata, read the
same way; without it, tokens stand for them and `il.metadataSource` is null. A
method with no IL, such as an abstract method or one the runtime implements, has
`il` null and an `ilNote` that says why. A string literal is cut after 1,000 characters.

`ilCheck` checks the IL as the runtime would, for broken IL such as a profiler
can write: the body's header and the local variables' signature, as the
runtime reads them before it compiles the method; every token against the end
of its table; how the exception clauses lie and nest (ECMA-335 I.12.4.2.7 and
II.19), and that no branch other than `leave` crosses their edges; and, with
ILVerify, the evaluation stack and the types on it at every instruction and what
every token names, against the assemblies the process loaded. Each problem in
`ilCheck.problems` has its IL offset, ILVerify's or DumpMiner's code for it, a
message, the types found and expected where they
apply, the token, and its `effect`: what the runtime does with it and, in
`exception`, what it throws:

| `effect` | What the runtime does |
|---|---|
| `rejected` | The JIT compiler, or the runtime before it, refuses the method: `InvalidProgramException`, or `BadImageFormatException` for a bad header, local signature or token |
| `unresolved` | A token names something the loaded modules do not define: `TypeLoadException`, `MissingMethodException` or `MissingFieldException` when the method is compiled |
| `throws` | The method compiles, and the instruction throws when it runs, such as `MethodAccessException` |
| `type-unsafe` | The JIT compiler trusts the types on the stack and compiles the IL as written: the code then uses a value as a type it is not |
| `unverifiable` | Legal IL that only a verifier objects to, as compilers emit for unsafe code, pointers and `Unsafe`; it runs as written |

`ilCheck.limits` says what was not checked, such as tokens a profiler added
that could not be read, assemblies the process did not load, or the code after
a problem ILVerify stops at, such as a stack underflow; `ilCheckNote`
says why there is no check. In Markdown, the IL check is a table of the
problems that are not `unverifiable`, with a count of those that are, and the
IL the module defines follows when it differs.

The native code is read the same way; `disassembly.source` says where. Code for
other processors, such as Arm64, is not decoded yet: `disassembly` is null and
`disassemblyNote` says why, and the IL-to-native map still gives the ranges. A
call target is named from what the dump holds. A call through a ReadyToRun
import cell the dump lacks, as heap dumps lack module images, shows the cell
only. A JIT helper is named only when the runtime names it from the dump; on
Linux dumps it names none, so calls to helpers such as the allocator and the
write barrier show their address only.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`method-report.schema.json`](../schemas/1.3/method-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. It exits with 0; with 1
and a report whose status says why when no runtime could be opened or another
runtime could not be; and with 2 for `unknown-method` or an address that is not
`0x` and 1 to 16 hexadecimal digits.

### `decompile <dump> <target>`

Decompiles code of the dump into C#, with the [ILSpy](https://github.com/icsharpcode/ILSpy)
decompiler library (ICSharpCode.Decompiler):

- a method, by its method descriptor (`methodDesc` of a method reference) or any
  address in its native code, such as a frame's `instructionPointer` in `threads`;
- a type with its members and nested types, by its full name as reflection writes
  it: `Namespace.Type`, `Namespace.Outer+Inner` for a nested type, `Namespace.List`1`
  for a generic one, optionally after its module's file name and `!`, as
  `App.dll!Namespace.Type`, when two modules define the same name;
- a method or a type by its metadata token after its module's file name and `!`:
  `App.dll!0x06000123` for a method, `App.dll!0x02000011` for a type, as `metadata`
  and method references give them;
- a whole module, by its file name, such as `App.dll`, written as a C# project
  into the folder given with `--project`: a project file, a C# file per type, and
  a `references` folder with the assemblies it builds against that are not part of
  the .NET runtime. The project runs no source generators: the code already holds
  what they wrote when the module was built.

The image is the module as the dump holds it. When the dump lacks pages of it,
as a heap dump lacks the pages of module images, the same build of the module
is used: the file on this machine, the program's folder (`--program`), the symbol
cache, or a symbol server for files of the runtime (see
[Dump access](dump-access.md)); `source` says which. A module generated at run
time with Reflection.Emit has no image to decompile: the report says so with the
reason `image-not-found`.

The decompiler resolves the assemblies the code references from the dump first,
then from this machine: the folder of the module's file, and the same build of the
runtime. The runtime loads an assembly only when code first uses one of its types,
so a process that ran the module seldom loaded all of them, while the decompiler
reads every assembly the module's names, signatures and attributes lead to, also
through the assemblies it references. `notes` counts those it read on this machine
and names those neither holds; the code then names their types as the module refers
to them, and may read less well. `readOnThisMachine` lists each one read on this
machine: its version and the version the reference asks for, its file and whether it
is in the folder of the module's file or of the runtime, whether the module references
it itself or which other assemblies it read do, and the types it forwards to another
assembly (a facade such as `System.Runtime` forwards most of its types), with those
the module names and the assembly that defines each.
The C# is what the decompiler makes of the IL: names of local variables, and
constructs the compiler lowered (such as `async` methods, iterators, and pattern
matching), can differ from the source.

`links` lists the names in the code that open code of the same dump, in the
order of the code, each by where it starts, its length and the target
`decompile` takes for it: a type the code uses as its module's file name, `!`
and its full name, and a method it calls as its method descriptor when the
runtime made the method, or as its module's file name, `!` and its metadata
token otherwise. Fields, properties, local functions and names from modules the
dump lacks are not linked.

For a method, `sequencePoints` lists the lines of the code each range of its IL
became, in the order of the IL, as the decompiler places them: a frame's IL
offset finds the line its thread is on. The body of an `async` method or an
iterator is its state machine's `MoveNext`, so `method` names the method whose
IL each range is in. IL the compiler added that no line holds is left out. The
call that takes a `lock` statement's lock, which the C# does not write, is
placed on the `lock` statement, where the decompiler would put it on the first
line inside the lock, which a thread waiting for the lock has not reached.

| Option | Meaning |
|---|---|
| `--project <folder>` | Write the module the target names as a project into this new or empty folder. A folder that holds anything is the error `output-not-writable`, before the dump is read. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`decompile-report.schema.json`](../schemas/1.3/decompile-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. It exits with 0; with 1
and a report whose status says why when no runtime could be opened, another
runtime could not be, or the module's image was not found; and with 2 for
`unknown-method`, `unknown-type`, a module without `--project`, or a type name two
modules define.

### `metadata <dump> <target>`

Reads a module's metadata, as the module's image in the dump holds it, and says
what the runtime did with it:

- for a module, by its file name such as `App.dll`: its assembly name, version,
  MVID, load address and assembly attributes; the assemblies it references, each
  with whether the process had loaded one of that name; and its types, in
  metadata order, each with its token, kind, declaration, base type, member
  counts, and the method table the runtime made for it, or null when it made
  none. `--name` keeps the types whose full name contains a text, and `--skip`
  and `--top` select a [page](#pages-of-a-list) of them;
- for a type, by its full name as `decompile` takes it, optionally after
  `App.dll!`, or by its token as `App.dll!0x02000011`: its declaration, base type,
  interfaces, attributes and layout, and each field (with its constant, or its
  offset when the layout is explicit), method (with its RVA, its method descriptor
  when the runtime made one, and whether it was compiled), property, event and
  nested type, with its token, its declaration in C# and its attributes. The
  members count as one list, the fields, methods, properties, events and nested
  types in that order, of which `--skip` and `--top` select a
  [page](#pages-of-a-list) (`members`).

Declarations and attribute arguments are written in C# by the same decompiler
library as `decompile`, which reads the image and the assemblies it references
the same way, so `source` and `notes` mean the same. A method is refused: read it
with `method`, or give its type.

| Option | Meaning |
|---|---|
| `--name <text>` | List only the module's types whose full name contains this text, ignoring case. |
| `--top <n>` | List at most this many of the module's types, or of the type's members; 0 lists all. Default: 100. |
| `--skip <n>` | Leave out this many of the module's types, or of the type's members, first. Default: 0. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`metadata-report.schema.json`](../schemas/1.3/metadata-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

It takes the same DAC and symbol options as `analyze`. It exits with 0; with 1
and a report whose status says why when no runtime could be opened, another
runtime could not be, or the module's image was not found; and with 2 for
`unknown-type`, a method or an address, or a type name two modules define.

### `usages <dump> <member>`

Searches the code of the dump's modules for a field, a property or a method, and
lists

- the code that sets the field, with the expression it stores, those that store null
  or 0 first; a property setter, an object initializer and a constructor count as much
  as an assignment;
- the code that makes an object and leaves the field without a value, but not the code
  that stores null or 0 there itself, which is in the first list;
- the code that uses the value, or what the method returns, without a check for null
  or 0 in the same method: it reads or calls something of it, locks it, divides by it,
  asks a `T?` for its value, or passes it to a method that needs it.

[DM0016](rules/DM0016.md) does this for a value that an exception was thrown for, and
says what counts as a check and when the answer can be wrong. It needs no heap. It
says what the code does, and not what the program did.

`<member>` is `Namespace.Type.Member`, with `Outer+Inner` for a nested type and
``List`1`` or `List<T>` for a generic one, optionally after its module's file name and
`!`, such as `App.dll!Shop.Order.Customer`. For a property that only gives back a field,
an automatic one too, it searches for that field, and for any other property for what
its getter returns. A field's token (`App.dll!0x04000012`) names it too. A method's
name stands for every method of that name; for one of them, give its token
(`App.dll!0x06000123`), its method descriptor or an address in its native code. A
member that a type inherits is searched for in the type that defines it.

| Option | Meaning |
|---|---|
| `--top <n>` | List at most this many places of each kind; 0 lists all. Default: 100. |
| `--skip <n>` | Leave out this many places of each kind first. Default: 0. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`member-usage-report.schema.json`](../schemas/1.3/member-usage-report.schema.json), [explained](analysis-report.md#code-that-sets-and-uses-a-value)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |

Every module of the dump that can name the member is searched, .NET's own included. A
module whose code neither the dump nor this machine has is named in the report, as is a
method with too many ways through it to follow. A field that thousands of methods read
takes some seconds.

It takes the same DAC and symbol options as `analyze`. It exits with 0; with 1
and a report whose status says why when no runtime could be opened or another
runtime could not be; and with 2 for `unknown-type`, `unknown-method`, a member that
the type does not have, and a type that several modules define; the message lists the
choices.

### `roots <dump> <address>`

Shows why one object of the heap is alive: each root that reaches it, such as a
static or thread-static field, a GC handle or a thread's stack, with a shortest chain of
references from the root to the object, nearest roots first. Each step of a
chain names an object and the field of the step before it that references it,
as an `object-path` in the [analysis report](analysis-report.md#evidence) does,
and the chain's `signature` is computed the same way, so a finding's path to the
object and the chain from the same root have the same signature when they take
the same types. A thread's stack and the finalization queue count as one root
each. A word on a thread's stack that holds the object's address can be left from
earlier work. [What is measured](retained-report.md#what-is-measured) says when such
a word counts: on the stack of a thread that waits, only when nothing else keeps the
object alive.

A thread's stack names its `thread` and lists, in `stackSlots`, each stack slot
or register of the thread's frames that holds the object or an object that leads
to it, as SOS's `gcroot` lists them, each of which `gcroot` counts as a root: the
frame's index on the thread's [stack](#stack-dump---thread-id), its method with
its signature, its stack pointer, the slot with the register and offset it is
addressed from (`rbp-0x30`) or the register, the object it holds (and, for a
reference that points inside it, the address in `interiorAddress`), and `length`,
the objects on a shortest chain from that object to this one, both counted. The
stack's own chain is the shortest of them. The slots are the references the
runtime reports for the frames. The heap walk scans every word of a stack, so it
can find that a stack reaches the object only through a word no frame reports,
such as a stale one; that stack then lists no slots. `unreportedFrames` lists
the frames the runtime reports nothing of, whose `rootsNote` on `stack` is
`gc-information-missing`: any of them may hold the object, so a stack with no
slots may hold it through one of them rather than through a stale word. When the
frames' references were not read, `stackSlotsNote` says why, as `rootsNote` of
`stack` does, and `unreportedFrames` is null. A slot of the frame the thread
runs, stopped where the runtime never stops it for a garbage collection, has
`rootsNote` `stopped-outside-safe-point`, as the frame on `stack` does: the slot
may be wrong.

The corpus tests check the slots against SOS `gcroot` for objects the frames of
each corpus dump hold: every slot `gcroot` lists is listed, with a chain no
longer, and the slots that hold the object itself are the same. `gcroot` does
not walk again what an earlier root's walk went through, so it can leave out a
slot whose chain joins one it listed, and it shows the first chain it finds. Two
kinds of slot it lists are not compared: a chain through the runtime's array of
static fields, which here is the static field's root, and a ref into an object
or onto the stack, which the heap walk does not take for a reference.

The address is where the object starts, as for [`object`](#object-dump-address).
A chain follows an object's references and, from the key of a dependent handle, such
as the key of a `ConditionalWeakTable` entry, the handle to the object it keeps alive.
An object that no root reaches is not live (`live` false): it is garbage, which
a collection of its generation frees, after running its finalizer if it has
one. Objects in frozen segments, such as string literals, are the exception: the
garbage collector never frees them. An object held only by the locals of a
thread whose stack could not be read also reads as not live;
`unscannedThreadStacks` counts such threads. In a damaged dump
(`dump-damaged`), `live` is null where no root reaches the object: the lost part
can hold what kept it alive. `roots` is a
[page](#pages-of-a-list) of every root that reaches the object, nearest first.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`root-path-report.schema.json`](../schemas/1.3/root-path-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--skip <n>` | Leave out this many of the nearest roots first. Default: 0. |
| `--max-paths <n>` | Show at most this many roots; 0 shows all. Default: 10. |
| `--max-steps <n>` | Show at most this many steps of each chain, a third of them (rounded down) nearest the root and the rest nearest the object; 0 shows all. `omittedAfter` says where steps were left out. Default: 30. |

It builds the heap's reference graph, as `retained` does, and takes the same DAC
and symbol options as `analyze`. It exits like `object`, and fails like
`retained` with `resource-limit` when the heap is too large to index.

### `referrers <dump> <address>`

Shows what references one object of the heap, one step back, where `roots`
shows whole chains: the roots that reference it directly (a static or
thread-static field, a GC handle, a thread's stack, the finalization queue), and
every live object that references it. The objects are counted by type, most
first (`byType`), and listed in that order, then by address, each with how it
holds the object: `kind` `field` with the `field` (a field of a struct it holds
inline as `outer.inner`; null for a slot no declared field covers, such as the
saved locals of a .NET 11 runtime async continuation), `element` with the first
array `index` that holds it
(and the `field` of a struct element), or `dependent-handle` when a dependent
handle whose key it is keeps the object alive, as an entry of a
`ConditionalWeakTable` does. `slots` counts its references to the object.

Only references between live objects are indexed, so the referrers of an object
that no root reaches are not listed (`live` false, or null in a damaged dump;
`roots` and `referrers` null).

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`referrer-report.schema.json`](../schemas/1.3/referrer-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--type <name>` | List only the referrers of this type, by its full name as `byType` gives it. Every referrer is still counted by type. |
| `--skip <n>` | Leave out this many referrers first. Default: 0. |
| `--top <n>` | List at most this many referrers; 0 lists all. Default: 50. |

It builds the heap's reference graph as `roots` does, takes the same DAC and
symbol options as `analyze`, and exits and fails like `roots`.

### `rules`

Lists the rules of this version. `--json` writes them with their descriptions
and message templates ([`rule-catalog.schema.json`](../schemas/1.3/rule-catalog.schema.json)).

### `eval <corpus>`

Measures the accuracy of the rules on a labelled dump corpus, such as the one the
[corpus generator](../corpus/README.md) writes. Each case is analysed as `analyze`
would, and its findings are compared with the case's labels:

- A finding that matches an expected label is a true positive. Another finding of
  the same rule that matches the same label is a duplicate, counted neither way.
- A finding that matches a tolerated label is correct but not required.
- Any other finding is a false positive, including one with the right problem but
  the wrong subjects.
- An expected label that no rule found is a false negative. If the rule for that
  problem reported it as ruled out, it is also counted as ruled out wrongly: a
  confident wrong answer.
- A tolerated label is still true, so a rule's recall also counts the tolerated
  labels of its own problem: one the rule did not report is a miss for that rule
  (and ruled out wrongly if the rule ruled its problem out). Recall per problem
  and for all rules counts expected labels only, so a problem that is only ever
  tolerated has no recall there.
- Several rules can look for different causes of one problem: `memory-growth`
  is a collection that only grows, a memory cache without a size limit or a
  database context that lives as long as the app. A label that one of them found
  is not a miss of the others, in their recall or as ruled out wrongly.
- A rule that does not repeat what an earlier rule's finding already reports
  cites that finding in its `findingIds`. A label of the rule's problem whose
  subjects the cited finding names counts as found by the rule.
- A rule that could not decide because the dump lacks data it reads, such as the
  heap, or because it does not read the dump's runtime, such as .NET Framework,
  is not scored on that case; the report counts such cases per rule as
  inconclusive.

The report gives precision and recall, with their 95% Wilson intervals, for all
rules together, for each rule, for each rule on each OS and runtime, and for each
problem category; it lists every false positive and missed finding by case, and
the analysis time per dump. A problem that has expected findings but no rule yet
has a recall of 0%, so the overall recall is the share of the corpus's ground
truth that DumpMiner finds today.

| Option | Meaning |
|---|---|
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`evaluation-report.schema.json`](../schemas/0.3/evaluation-report.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--markdown-output <file>` | Also write the Markdown report to a file, for example for a CI job summary. |
| `--rule <id>` | Run only this rule; repeat the option to run several. The other rules count as not applicable. |
| `--max-cost stacks\|heap` | As for `analyze`. |
| `--time-limit <seconds>` | As for `analyze`, for each case's analysis. A case cut short by the limit or by a crash is analysed partially. The cases share one engine process, and the next case gets a new one after an engine crashed or was ended. |
| `--no-verify-dac-signature` | As for `analyze`. |

Output files cannot be in a case or series folder, which holds only the inputs.
Progress, one line per case, goes to standard error. The exit code is 0 when
every case was analysed and every series compared completely, whatever the
accuracy, and 1 when one was not; each case's and series' `status` and `error`
say which. A case whose rules only could not decide, as some cannot on .NET
Framework, counts as analysed: its `status` is `partial`, but no rule failed
or was cut short. The `timing`
section differs from run to run; ignore it when comparing reports.

When the corpus has series cases (dumps of one process over time, see the
[corpus](../corpus/README.md#series)), `eval` also compares each series with `diff`
and reports, in `series`, whether every labelled type of a growth series is
growing, where the diff ranks it among the growing types, where it ranks the
owner chain that holds the labelled field among the growing chains (a chain is a
growing owner whose parent is not growing, with the growing owners below it;
`labelledOwnerFirst` counts the series where it is first), and whether a trap
shows any growing type or owner. A series with a dump that could not be compared (`status` `partial`)
or whose diff failed (`failed`) is left out of these counts, as an inconclusive
rule is left out of a rule's. Series are left out with `--max-cost stacks`,
because a diff walks the heap, and a corpus of only series is then an error.

When cases label what was null or zero in their crashes, as the corpus's
[crash programs](../corpus/README.md#crash-programs) do, `eval` also compares that
with the [`faultingValue`](analysis-report.md#what-was-null-or-zero) of each
exception, and gives for each scenario, OS and runtime the share of crashes where:

- the analysis named the right place and no wrong one (`right`);
- it named a place that held a value, or any place for an exception that tells of
  no missing value, a trap (`wrong`);
- it also followed the value back to where it came from (`origins`);
- what it named is true, but not the place that a reader needs (`incomplete`), or
  it named nothing (`silent`).

A search that ended with an error in DumpMiner itself names nothing too. `eval` lists
the dumps with such an error (`failedSearches`), and its exit code is then 1, as for
a rule that failed.

When the labels also say of the other objects of the type how many are without the
value, and what those have in common, `eval` compares that with what
[DM0015](rules/DM0015.md) says. A comparison is `right` when every number is and it
finds all of what the labels name; `incomplete` when the numbers are right but it
finds only a part, or compares every object that has the field; `wrong` when a
number is, when it names something that the labels do not, or when it compares
where there is nothing to compare with; and `silent` when it compares nothing.
`trait` is the share found of what the objects have in common.

When the labels say what the program's other code does with the member that had no
value, `eval` compares that with what [DM0016](rules/DM0016.md) finds, by method:

- of the methods that fail without the value too, how many it lists as using it without
  a check (`unchecked`, `uncheckedFound`);
- of the methods that it lists, how many do not fail (`reported`, `wrong`);
- of the methods that set the field and of those that leave it without a value, how many
  it lists (`setters`, `writers`);
- of the methods that make an object which has a value there when they are done with it,
  how many it says leave the object without one (`makers`, `makersWrong`).

The programs that DumpMiner was built with and the ones held out for the
measurement are counted apart, in all three.

The JSON report's `schemaVersion` follows the rules of the
[analysis report](analysis-report.md#versioning). Version 0.2 counts the tolerated
labels of a rule's problem in that rule's recall and adds `series`. Version 0.3
adds `faultingValues`, `comparisons`, `usages` and each case's `crashes`.

CI runs `eval` on the corpus it generates on each OS, adds the Markdown report to
the job summary, and uploads both reports as the `rule-accuracy-<os>` artifact.

### `eval-investigate <corpus>`

Has a language model investigate every case of a labelled corpus, as
`investigate` does with its default privacy settings, and scores each conclusion
against the case's labels: how often it diagnoses a labelled problem and one of
its labelled subjects, how often the problem is in its top three, how often it
diagnoses a problem that is not there, and how often it stays inconclusive.
`--held-out` keeps the rules of each case's problem out of the analysis, so the
model must find the problem with the other tools; the corpus's names are
neutralised so that no class name gives the problem away.
[Measuring investigations](investigate.md#measuring-investigations) describes
the method and the scores.

| Option | Meaning |
|---|---|
| `--held-out` | Hold out the rules of each case's problem, and for a trap the rules it tests. |
| `--max-tool-calls <n>` | As for `investigate`, in each case. Default 8; 0 measures conclusions from the opening calls alone. |
| `--case <id>` | Only this case; repeat the option for several. |
| `--investigations <folder>` | Also write each case's investigation, with what was sent, to `<case>.json` in this folder. |
| `--combine <report>...` | Instead of investigating, combine the JSON reports of parts of a corpus, run with one model under one condition. |
| `--format markdown\|json` | Report format. Default: `markdown`. |
| `--json` | Same as `--format json` ([`investigation-evaluation.schema.json`](../schemas/0.3/investigation-evaluation.schema.json)). |
| `--output`, `-o <file>` | Write the report to a file instead of standard output. |
| `--markdown-output <file>` | Also write the Markdown report to a file. |

The model options are `explain`'s, and the dump options `investigate`'s.
Progress, one line per case, goes to standard error. The exit code is 0 when
every case was investigated, whatever the scores, and 1 when one failed; its
`error` says why.

### `schema [<name>]`

Writes the JSON Schema of one of DumpMiner's JSON outputs, for the version that
is installed. The name is one of:

- a command's report: `analysis-report` (the default), `rule-catalog`,
  `dump-info`, `error-report`, `module-report`, `explanation`, `memory-report`,
  `diff-report`, `retained-report`, `whatif-report`, `thread-report`,
  `threadpool-report`, `timer-report`, `async-report`, `lock-report`,
  `type-report`, `object-list-report`, `heap-query-report`,
  `field-list-report`, `object-report`, `object-comparison`,
  `stack-report`, `method-report`, `decompile-report`, `metadata-report`,
  `member-usage-report`, `root-path-report`, `referrer-report`, `handle-report`,
  `finalizer-queue-report`, `segment-report`, `runtime-report`, `whatis-report`,
  `exception-list-report`, `string-report`, `sync-block-report`,
  `heap-verification-report`, `out-of-memory-report`, `memory-read-report`,
  `reproduce-report`;
- the queries that come with DumpMiner, `query-catalog`, and what `query --file`
  reads, `heap-query`: the one format here that DumpMiner reads and you write;
- an investigation or an evaluation: `investigation`, `evaluation-report`,
  `investigation-evaluation`;
- the result of an [MCP tool](mcp.md#tools): `mcp-opened-dump`,
  `mcp-closed-dump`, `mcp-analysis-overview`, `mcp-finding-detail`,
  `mcp-evidence-list`, `mcp-module-list`, `mcp-extracted-modules`,
  `mcp-thread-list`, `mcp-threadpool-view`, `mcp-timer-list`, `mcp-async-list`,
  `mcp-lock-list`, `mcp-type-list`, `mcp-object-list`, `mcp-handle-list`,
  `mcp-finalizer-queue`, `mcp-segment-list`, `mcp-runtime-view`,
  `mcp-whatis-view`, `mcp-exception-list`, `mcp-string-list`,
  `mcp-field-list`, `mcp-heap-query`, `mcp-sync-block-list`,
  `mcp-heap-verification`, `mcp-out-of-memory`,
  `mcp-object-view`, `mcp-saved-object`, `mcp-memory-read-view`,
  `mcp-saved-memory`, `mcp-object-comparison`, `mcp-stack`, `mcp-method-view`,
  `mcp-decompile-view`, `mcp-metadata-view`, `mcp-usage-view`, `mcp-root-path-view`,
  `mcp-referrer-view`, `mcp-memory-view`, `mcp-retained-view`,
  `mcp-whatif-view`, `mcp-diff-view`, `mcp-reproduction`.

`dumpminer schema --help` lists the same names.

## Pages of a list

A list that options page through is an object in a JSON report: `items` is
the page, `total` the number of items in the whole list, after any filter such
as `--name` or `--min-bytes`, `skip` the number left out before the page
(`--skip`, or `--element-offset` for the elements of an array and the methods
of a delegate in `object`; in `compare-objects`, the elements that differ
before the index `--element-offset` gives; `total` when it is past the end),
and `truncated` whether items follow the page. A type's members, in
`metadata`, keep their kinds apart: the object holds `fields`, `methods`,
`properties`, `events` and `nestedTypes` in place of `items`, paged as one list
in that order. A list no option pages through is a plain array; the steps of a
chain in `roots`, which `--max-steps` shortens in the middle, say where with
`omittedAfter`.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | The command ran and its result is complete. Findings do not change the exit code. |
| 1 | The result is incomplete: a runtime in the dump could not be opened, a rule failed, the dump lacks the heap that `retained`, `whatif`, `types`, `objects`, `query`, `fields`, `object`, `roots` or `referrers` reads or a damaged dump lost part of it (`dump-damaged`), a rule could not decide because the dump lacks part of the heap or because it does not read the dump's runtime (as on .NET Framework), the dump does not describe all of the process's memory, the analysis ran past `--time-limit` or its engine process crashed, a module could not be extracted complete, the command was cancelled, or the model could not explain the report or reach a conclusion. The report or output (status `partial` or `failed` for an analysis) says which. When the command was cancelled or the time limit passed before the dump was open, there is no report, and the output is an error report with the code `cancelled` or `time-limit`. For `diff`, a dump could not be compared, or its owners could not be measured. For `eval`, a case was not analysed or compared completely; a case whose rules only could not decide, as on .NET Framework, still counts as analysed. |
| 2 | The command could not run: invalid arguments, a missing setting, a dump, report, DAC, corpus or output file that cannot be used, a dump beyond what this version can measure, or DumpMiner ran out of memory. |
| 3 | DumpMiner failed unexpectedly. This is a bug: please [report it](https://github.com/dudikeleti/DumpMiner/issues). |

## Errors

Error messages go to standard error, and nothing else goes to standard output.
When the output format is JSON or SARIF (`--json`, `--format json`,
`--format sarif`),
an error is also written to standard output as JSON
([`error-report.schema.json`](../schemas/1.3/error-report.schema.json)), so a
program that expects JSON always gets it:

```json
{
  "schemaVersion": "1.3",
  "error": {
    "code": "unknown-rule",
    "message": "There is no rule DM0999.",
    "hint": "Run dumpminer rules to list the rules."
  }
}
```

| `code` | Meaning |
|---|---|
| `invalid-arguments` | An unknown option, a missing argument or a malformed value, or fewer than two dumps for `diff`. |
| `dump-not-found` | The dump file does not exist. |
| `dump-unreadable` | The file is empty or not a dump (it does not start with a minidump, ELF core or Mach-O core header), or it is damaged or cannot be opened. This includes ClrMD failing while it reads the dump: the message names the exception and the ClrMD method that threw it, and standard error has the stack trace. |
| `dump-truncated` | The dump file is shorter than its own headers describe, as when a copy or download stopped early, and even its headers are cut, or what is left holds no .NET runtime. The message gives the file's size and the size its headers describe. A cut file whose runtime is listed opens instead, with that runtime's `errorCode` `dump-truncated` and exit code 1; see [Opening dumps](dump-access.md#incomplete-and-other-files). |
| `dac-not-found` | The file given with `--dac` does not exist. |
| `unknown-rule` | A rule given with `--rule` does not exist in this version. |
| `corpus-not-found` | The corpus folder given to `eval` does not exist. |
| `corpus-invalid` | The corpus folder has no `labels.json` or `series.json`, or one cannot be read. |
| `output-not-writable` | An output file cannot be written, or it would overwrite an input, such as the dump, the DAC, or a file in a corpus case folder; or the folder given with `--extract` or `--project` is not empty or cannot be written. |
| `report-unreadable` | The input of `explain` is JSON but not an analysis report of this version. |
| `unknown-object` | No object of the heap starts at the address given to `object`, `roots` or `referrers`: it is inside an object, in free space, or outside the heap. |
| `unknown-method` | The address given to `method`, `decompile` or `usages` is neither a method descriptor nor in a method's native code. |
| `unknown-type` | No module of the dump defines a type of the name or token given to `decompile`, `metadata` or `usages`, or the dump's runtime has no module of the name given; or no type has its method table at the address given to `runtime`, or no loaded type has the name. |
| `unknown-thread` | The runtime has no thread with the managed ID given to `stack`. |
| `ai-not-configured` | `explain` has no model to use, or its API key is missing. |
| `ai-unavailable`, `ai-model-not-found`, `ai-request-failed`, `ai-answer-unusable` | The model could not explain the report. These are written in the explanation's `error`, with exit code 1; see [Explanations by a language model](ai.md#exit-codes-and-errors). |
| `resource-limit` | `retained`, `whatif`, `roots` or `referrers` cannot measure the dump: it has more live objects or references than an index can number, or the temporary folder has no room for the reference graph. Any command fails with it when DumpMiner runs out of memory or of stack space; the hint says what helps. This is a limit of the machine, not a bug. |
| `cancelled` | The command was cancelled before it had a result. Exit code 1. |
| `time-limit` | Opening the dump took longer than `--time-limit`. Exit code 1. |
| `engine-crashed` | The engine process crashed while it opened the dump, usually because the DAC crashed on a damaged dump. Exit code 2. |
| `internal-error` | DumpMiner failed unexpectedly. Exit code 3. |
| `unknown-handle`, `unknown-item` | Only in the results of the MCP server; see [Serving AI agents over MCP](mcp.md#results). |

New codes may be added; treat an unknown code as a generic failure.
