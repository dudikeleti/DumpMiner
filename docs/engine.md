# The engine protocol

A program that shows DumpMiner's analysis to people or agents, such as the
[MCP server](mcp.md) or the command-line tool's `analyze`, does not read dumps in
its own process. It starts one engine
process per open dump and talks to it with this protocol. The .NET runtime's data
access component (DAC), which the engine loads to read a dump, can crash or hang on a
damaged dump; that then ends or blocks only that dump's engine. The decision is
[ADR 0016](adr/0016-one-engine-process-per-dump.md).

The engine is `dumpminer engine`, a hidden command of the command-line tool. In
.NET, `DumpMiner.Engine.EngineClient` is a complete host:

```csharp
await using EngineClient engine = await EngineClient.StartAsync(new EngineLaunch("dumpminer", ["engine"]), Console.Error.WriteLine);
DumpInfo info = await engine.RequestAsync(EngineProtocol.Open, new OpenRequest { Path = dumpPath },
    EngineJsonContext.Default.OpenRequest, AnalysisJsonContext.Default.DumpInfo, notification: null, CancellationToken.None);
```

## Messages

Messages are [JSON-RPC 2.0](https://www.jsonrpc.org/specification), one UTF-8 JSON
object per line, on the engine's standard input (from the host) and standard
output (from the engine). The engine writes logs to standard error, which the host
must read so that the engine never blocks on a full pipe. `EngineClient` keeps the
last lines for its crash report and passes each line to the log callback it was
started with.

```json
{"jsonrpc":"2.0","id":1,"method":"initialize"}
{"jsonrpc":"2.0","id":1,"result":{"engineVersion":"2.0.0-dev+b0087c7","protocolVersion":"5","schemaVersion":"1.3","methods":["initialize","open","analyze","modules","extract","threads","locks","types","objects","strings","query","fields","sync-blocks","verify-heap","out-of-memory","handles","finalizer","segments","exceptions","threadpool","timers","async","object","compare-objects","stack","method","decompile","metadata","usages","roots","referrers","retained","whatif","memory","reproduce","runtime","whatis","read-memory","census","close"]}}
```

| Method | Parameters | Result |
|---|---|---|
| `initialize` | none | `engineVersion`, `protocolVersion`, `schemaVersion` of the documents it returns, and the `methods` it serves. Send it first, and refuse an engine of another build, as `EngineClient.StartAsync` does: it requires the same `engineVersion`, which names the commit, and `protocolVersion`. |
| `open` | `path`, and optionally `dacPath`, `verifyDacSignature`, `symbolServers`, `symbolCache`, `offline`, `programFolder`, as the [command-line options](dump-access.md) | The [dump information](../schemas/1.3/dump-info.schema.json) of `dumpminer info --json`. An engine has one dump open at a time. |
| `analyze` | `rules` (IDs; all when left out), `maxCost` (`stacks` or `heap`, default `heap`), `timeLimitSeconds` (more than 0; no limit when left out), `statedTimeLimitSeconds` (the limit as the caller set it, which the verdict names when checks ran past it; `timeLimitSeconds` is then the part of it left, and is named when this is left out) | The [analysis report](analysis-report.md) of `dumpminer analyze --json`. Rules still running when the time limit passes, and the rules after them, are `cancelled` with `reasonCode` `time-limit`. |
| `modules` | `names` (file name parts) or `imageBases` (each module's `imageBase`; an address where no module is loaded is `invalid-arguments`, and so are both together); all modules when both are empty; the native libraries are chosen by `names` only, and left out when `imageBases` is given. `image` (default false) | The [module report](../schemas/1.3/module-report.schema.json) of `dumpminer modules --json`, without extraction; with `image`, of `dumpminer modules --image --json`, with what the file of each module listed says about itself ([Extracting modules](modules.md#what-a-modules-file-says-about-itself)). |
| `extract` | `folder` (a full path), `names` (file name parts) or `imageBases` (each module's `imageBase`, `0x` and hexadecimal digits, as the module report gives it; an address where no module is loaded is `invalid-arguments`, and so are both together); all modules when both are empty | The module report of `dumpminer modules --extract <folder> --json`: the modules written as files into `folder`, which must be missing or empty, with one extraction per module ([Extracting modules](modules.md)). A folder that is not empty, is a file or cannot be written to fails with `output-not-writable`, and a relative `folder` with `invalid-arguments`; a module that could not be written complete is listed with its notes. A cancelled request leaves the files it wrote. A host that lets the user pick any folder writes into a new one inside it, as `ModuleExtractor.CreateFolder` makes them. |
| `threads` | none | The [thread report](../schemas/1.3/thread-report.schema.json) of `dumpminer threads --json`. The engine reads the stacks once per open dump and returns the same report again, so a host can page through it with one request per page. |
| `locks` | `skip` (default 0), `top` (0 for all; default 0) | The [lock report](../schemas/1.3/lock-report.schema.json) of `dumpminer locks --json`. The engine reads the locks once per open dump and lists them again with each request's parameters, so a host can page through them with one request per page. |
| `types` | `skip` (default 0), `top` (0 for all; default 50), `minBytes` (default 0), `nameContains`, `liveness` (`live`, `dead` or `all`; default `live`), `generation` (`gen0`, `gen1`, `gen2`, `large`, `pinned` or `frozen`; the whole heap when left out), `byMethodTable` (default false) | The [type report](../schemas/1.3/type-report.schema.json) of `dumpminer types --json`. The engine keeps the first count of the live objects on the open dump (see [Shared walks](#shared-walks)) and lists it again with each request's parameters; a request with another `liveness`, a `generation` or `byMethodTable` walks every segment once and keeps that count instead. |
| `objects` | `type` (its full name, as the type report names it) or `methodTable` (`0x` and hexadecimal digits), `minBytes` (default 0; above 0 without either), `maxBytes` (at least `minBytes`; no limit when left out), `liveness` and `generation` (as for `types`), `skip` (default 0), `top` (0 for all; default 50) | The [object list](../schemas/1.3/object-list-report.schema.json) of `dumpminer objects --json`. The engine walks the heap once for each new selection of objects and lists the last one's objects again with each request's `skip` and `top`, so a host can page through them with one request per page. |
| `strings` | `liveness` (as for `types`), `minCount` (1 or more; default 2), `maxLength` (0 to 4096; default 100), `skip` (default 0), `top` (0 for all; default 50) | The [string report](../schemas/1.3/string-report.schema.json) of `dumpminer strings --json`. The engine counts the strings once for each new `liveness` and lists the last count again with each request's other parameters. |
| `query` | `query` (a [heap query](heap-queries.md#the-format)), `skip` (default 0), `top` (0 for all; default 50), `maxTextLength` (0 for all; default 200), `withholdText` (default false) | The [heap query report](../schemas/1.3/heap-query-report.schema.json) of `dumpminer query --json`. With `withholdText`, texts give only their length, and a query that compares what is in one fails. The engine walks the heap once for each new query and lists the last answer again with each request's other parameters. A name no object has, and a value a field cannot have, fail with `invalid-arguments`, whose message lists what there is. |
| `fields` | `type` (its full name), `derived` (default true), `path` | The [field list](../schemas/1.3/field-list-report.schema.json) of `dumpminer fields --json`: what `query` can read of the live objects of the type, or of those that the field at `path` references. A `path` that names no field fails with `invalid-arguments`. |
| `sync-blocks` | `heldOnly` (default false), `skip` (default 0), `top` (0 for all; default 100) | The [sync block report](../schemas/1.3/sync-block-report.schema.json) of `dumpminer sync-blocks --json`. The engine reads the sync block table once per open dump and lists it again with each request's parameters. |
| `verify-heap` | `skip` (default 0), `top` (0 for all; default 100) | The [heap verification report](../schemas/1.3/heap-verification-report.schema.json) of `dumpminer verify-heap --json`. The engine checks the heap once per open dump and lists the corruptions again with each request's `skip` and `top`. |
| `out-of-memory` | none | The [out-of-memory report](../schemas/1.3/out-of-memory-report.schema.json) of `dumpminer out-of-memory --json`, read once per open dump. |
| `handles` | `kinds` (all when empty), `type`, `skip` (default 0), `top` (0 for all; default 50) | The [handle report](../schemas/1.3/handle-report.schema.json) of `dumpminer handles --json`. The engine reads the handle table once per open dump and lists it again with each request's parameters. |
| `finalizer` | `readyOnly` (default false), `type`, `skip` (default 0), `top` (0 for all; default 50) | The [finalizer queue report](../schemas/1.3/finalizer-queue-report.schema.json) of `dumpminer finalizer --json`. The engine reads the finalization queues once per open dump and lists them again with each request's parameters. |
| `segments` | `skip` (default 0), `top` (0 for all; default 0) | The [segment report](../schemas/1.3/segment-report.schema.json) of `dumpminer segments --json`, read once per open dump and listed again with each request's parameters. |
| `exceptions` | `type`, `liveOnly` (default false), `skip` (default 0), `top` (0 for all; default 50) | The [exception list](../schemas/1.3/exception-list-report.schema.json) of `dumpminer exceptions --json`. The engine walks the heap once per open dump and lists its exceptions again with each request's parameters. A heap too large to index fails with `resource-limit`. |
| `threadpool` | `queue`, `callback`, `skip` (default 0), `top` (0 for all; default 50) | The [thread pool report](../schemas/1.3/threadpool-report.schema.json) of `dumpminer threadpool --json`. The engine reads the pool once per open dump. |
| `timers` | `kind`, `callback`, `skip` (default 0), `top` (0 for all; default 50) | The [timer report](../schemas/1.3/timer-report.schema.json) of `dumpminer timers --json`. The engine reads the timer queues once per open dump. |
| `async` | `method`, `address`, `includeTaskOnlyChains`, `garbageOnly` (default false), `skip` (default 0), `top` (0 for all; default 50), `maxFrames` (0 for all; default 100) | The [async call report](../schemas/1.3/async-report.schema.json) of `dumpminer async --json`. The engine walks the heap once per open dump. An address that is not `0x…` fails with invalid parameters; a heap too large to index fails with `resource-limit`. |
| `object` | `address` (`0x` and hexadecimal digits), `elementOffset` (default 0; the first array element or delegate method), `maxElements` (0 for all; default 100), `maxTextLength` (0 for all; default 1024), `retained` (default false), `save` (`path`, a full path to a new file, and `raw`, default false) | The [object report](../schemas/1.3/object-report.schema.json) of `dumpminer object --json`, unredacted. An address where no object starts fails with `unknown-object`. With `save`, the engine also writes the object to that file as `object --save` does; a file that exists or cannot be written fails with `output-not-writable` and nothing is left behind. With `retained`, the report also says what the object keeps alive and what keeps it alive: the first such request computes the heap's dominator tree, which the engine keeps until the dump closes (see [Shared walks](#shared-walks)); a heap too large to index fails with `resource-limit`. |
| `compare-objects` | `left`, `right` (addresses, as for `object`), `elementOffset` (default 0), `maxElements` (0 for all; default 100) | The [object comparison](../schemas/1.3/object-comparison.schema.json) of `dumpminer compare-objects --json`, unredacted. An address where no object starts fails with `unknown-object`. |
| `stack` | `thread` (a managed thread ID) or `osThread` (an operating system thread ID, as a number), `skip` (default 0), `top` (0 for all; default 100) | The [stack report](../schemas/1.3/stack-report.schema.json) of `dumpminer stack --json`, unredacted. A managed thread ID the runtime does not have, or an OS thread ID the dump does not have, fails with `unknown-thread`; an OS thread the runtime has no record of returns its row of the thread table, its native frames and `threadNote` `no-runtime-thread`. Unless the dump was opened `offline`, the engine can download the PDBs of the runtime's own modules into the symbol cache. |
| `method` | `address` (`0x` and hexadecimal digits: a method descriptor, or an address in the method's native code) | The [method report](../schemas/1.3/method-report.schema.json) of `dumpminer method --json`, unredacted. An address that is neither fails with `unknown-method`. |
| `decompile` | `target` (as `dumpminer decompile` takes it: `0x` and a method descriptor or an address in a method's native code, or a type's full name optionally after `Module.dll!`), `withholdStrings` (replace string literals and the text of interpolated strings with `<withheld>`; default false) | The [decompile report](../schemas/1.3/decompile-report.schema.json) of `dumpminer decompile --json`. An address that is no method fails with `unknown-method`, a name that is no type with `unknown-type`; a module's file name (a project is files, and the engine writes none) and a type name two modules define fail with -32602. |
| `metadata` | `target` (as `dumpminer metadata` takes it: a module's file name, or a type's full name or `Module.dll!0x02…` token), `name` and `skip` and `top` (filter and page a module's types; `top` 0 for all, default 100), `memberSkip` and `memberTop` (page a type's members, the fields, methods, properties, events and nested types in that order; `memberSkip` default 0, `memberTop` 0 for all, default 0), `withholdStrings` (replace string constants and string attribute arguments with `<withheld>`; default false) | The [metadata report](../schemas/1.3/metadata-report.schema.json) of `dumpminer metadata --json`. A name that is no module or type fails with `unknown-type`; a method, an address and a type name two modules define with `invalid-arguments`. |
| `usages` | `target` (as `dumpminer usages` takes it: a field, a property or a method as `Namespace.Type.Member`, optionally after `Module.dll!`, a field's or a method's token after `Module.dll!`, or `0x` and a method descriptor or an address in a method's native code), `skip` and `top` (page each list of places alike; `skip` default 0, `top` 0 for all, default 100) | The [member usage report](../schemas/1.3/member-usage-report.schema.json) of `dumpminer usages --json`, unredacted. An address that is no method fails with `unknown-method`, a name that is no type with `unknown-type`; a type that has no such member and one that several modules define with `invalid-arguments`. The answer to the last target is kept, so the next page comes at once. |
| `runtime` | `type` (a method table `0x…` or a loaded type's full name; left out for the domains) | The [runtime report](../schemas/1.3/runtime-report.schema.json) of `dumpminer runtime --json`: the application domains with their loader heaps and the JIT compiler's code heaps, or one type's method table, slots, interface map and static fields with their values. A type that is not loaded fails with `unknown-type`; a name several loaded types have with `invalid-arguments`. |
| `whatis` | `value` (an address or a metadata token as `0x…`, or a module's file name, `!` and a token) | The [whatis report](../schemas/1.3/whatis-report.schema.json) of `dumpminer whatis --json`: what the value is in the dump, the most specific first. A value that is neither an address nor a token fails with invalid parameters. |
| `read-memory` | `address` (`0x` and hexadecimal digits), `length` (1 to 65536; default 128), `unit` (`bytes`, the default, `words`, `dwords`, `qwords` or `pointers`), `save` (`path`, a full path to a new file, and `fillUnreadable`, default false) | The [memory read](../schemas/1.3/memory-read-report.schema.json) of `dumpminer read --json`, unredacted: the range's rows, what each pointer points to, what the first address is, and the bytes the dump does not hold with why. With `save`, the engine also writes the bytes to that file as `read --save` does; a range the dump does not hold whole, without `fillUnreadable`, fails with `invalid-arguments` and writes nothing, a file that exists or cannot be written with `output-not-writable`, and a relative `path` with -32602. |
| `roots` | `address`, `skip` (default 0), `maxPaths` (0 for all; default 10), `maxSteps` (0 for all; default 30) | The [root path report](../schemas/1.3/root-path-report.schema.json) of `dumpminer roots --json`. The engine builds the heap's reference graph once per open dump and searches it again for each request. An address where no object starts fails with `unknown-object`, and a heap too large to index with `resource-limit`. |
| `referrers` | `address`, `type` (a full type name; every type when left out), `skip` (default 0), `top` (0 for all; default 50) | The [referrer report](../schemas/1.3/referrer-report.schema.json) of `dumpminer referrers --json`. It searches the reference graph that `roots` builds: the first of the two requests builds it, and later ones of either reuse it. Errors as for `roots`. |
| `retained` | `skip` (default 0), `top` (0 for all; default 50), `minBytes` (default 1048576) | The [retained report](../schemas/1.3/retained-report.schema.json) of `dumpminer retained --json`. The engine measures the heap once per open dump and lists each later request from that measurement; only a request with a smaller `minBytes` than every earlier one measures again (see [Shared walks](#shared-walks)). A heap too large to index fails with `resource-limit`. |
| `whatif` | `cuts` (`root:`, `field:` or `owner:` text, at least one), `skip` (default 0), `top` (0 for all; default 50), `minBytes` (default 1048576) | The [what-if report](../schemas/1.3/whatif-report.schema.json) of `dumpminer whatif --json`, measured on each request. A cut that matches no reference fails with `invalid-arguments`, and a heap too large to index with `resource-limit`. |
| `memory` | `measureFreeSpace` (default true) | The [memory report](../schemas/1.3/memory-report.schema.json) of `dumpminer memory --json`, measured on each request; `measureFreeSpace` false skips the heap walk, as `--no-free-space` does. A dump that does not describe all of the process's memory gives a `partial` report, not an error. |
| `reproduce` | `worker` (`fileName`, `arguments` and optionally `environment`: how to start the DumpMiner command-line tool's hidden `rerun` command), `thread`, `frame`, `program` and `fixed` (full paths of existing folders), `timeLimitSeconds` (1 to 3600; default 20) | The [reproduce report](../schemas/1.3/reproduce-report.schema.json) of `dumpminer reproduce --json`, unredacted. It runs code from the dump in a sandbox, one process per rerun, started with `worker`: a host sends it only when its user allowed that, as the MCP server's `--allow-reproduce` does. A folder that is not a full path fails with -32602, one that does not exist with `invalid-arguments`. |
| `census` | `owners` (default true) | The dump's live objects by type, and by owner, which `dumpminer diff` compares: a `HeapCensus` in a format that passes only between processes of one build and has no schema. The host compares the censuses of several engines with `DumpDiff.Compare`. The engine takes the census once for requests without `owners` and once for requests with them (see [Shared walks](#shared-walks)), and every later request of the same kind reuses it. A dump whose heap cannot be walked gives a census that says why, and owners that cannot be measured are left out with a note, instead of an error. |
| `close` | none | `{}`. Closes the open dump, if any, so that the engine can open another, as `dumpminer eval` does to analyse a corpus with one engine. |

Results are DumpMiner's JSON documents as the command-line tool writes them, with
paths and exception messages. A host that passes them on applies its own privacy
rules, as the MCP server does.

While `analyze` runs, the engine sends `analyze/progress` notifications with the
request's `requestId` (its `id` when that is a number, otherwise 0) and either a
rule that completed or, at the end of the rules of one cost, the `stageCost` and
the `verdict` so far. A host can show a first verdict from the fast rules while the
heap rules still run. For a rule, the notification has its `run`, and the
`findings`, `evidence` (keyed by ID, in the order the rule added it), `links` and
`ms` it reported, which is everything the report holds of the rule. So when the
engine ends before it answers, a host can still build a partial report from the
rules that completed. These properties have no published schema: a host reads them
only from an engine of its own build.

In .NET, `EngineAnalysis.AnalyzeAsync` runs an analysis this way and always ends
with a report: the engine's, or one that `AnalysisRecorder` builds when the engine
crashes or is ended. A rule that was running when the engine crashed is then
`failed`, and the rules after it `cancelled`, all with `reasonCode`
`engine-crashed`. When the engine passes `timeLimitSeconds` and does not stop, the
rules are `cancelled` with `time-limit`. The command-line tool and the MCP server
both use it.

A host matches each response to its request by `id`, and must not rely on their
order. The engine serves one request at a time, in the order they arrive. A
host can open the same dump in a second engine for the methods that read no more
than the stacks stage of an analysis (`EngineProtocol.QuickMethods`: `modules`,
`threads`, `locks`, `sync-blocks`, `out-of-memory`, `stack`, `handles`,
`finalizer`, `segments`, `threadpool`, `timers`, `object` without `retained`,
`compare-objects`, `method`, `decompile`, `metadata`, `usages`, `runtime`, `whatis`,
`read-memory`), as the MCP server and the desktop host do while the first engine
runs a long request.

## Shared walks

`analyze`, `types`, `objects`, `query`, `fields`, `retained`, `census`, `object`
with `retained`, `roots`, `referrers` and `whatif` share the walks of the open dump's heap, which
take seconds on a large dump. A shared result is the one that the request would
have got at the time of the walk or measurement it comes from, its timing
included.

- The heap marked from its roots is kept until the dump closes, from the first
  request that marks it: an `analyze` whose heap rules run, `types`,
  `retained`, `census` with `owners`, `object` with `retained`, `roots`,
  `referrers` or `whatif`. Its reference graph and dominator tree are kept too,
  from the first request that needs them, with their temporary files when they
  are large ([Cost](retained-report.md#cost)). On the 8.9 GB dump of the
  corpus's large heap, after `analyze`, `types` took 0.02 s, `retained` 2.8 s,
  `roots` 1.2 s and an owner `whatif` 4.8 s, where each walked the heap again
  for 10 to 32 s before.
- Every walk counts the live objects by type, and the engine keeps the first
  count. `types`, and a `census` without `owners`, list that count instead of
  walking the heap. `objects` walks the heap for each new type and size.
- `retained` lists from the kept dominator tree; the measurement with the
  smallest `minBytes` so far is kept, and requests with a larger one narrow it.
  A `census` with `owners` measures every owner from the tree and keeps the
  owners of a `minBytes` of 1048576.
- `roots` and `referrers` share an index of who references each object,
  reversed from the kept reference graph. `whatif` removes its cuts from a copy
  of the graph's references and computes only the dominators of the heap without
  them.
- `memory` and `exceptions` do not share these walks.

A second after its last answer, the engine gives the memory that the request left behind
back to the system, and keeps what the list above says. It does so again 40 seconds later,
when .NET's own pools of arrays let go of theirs. On a 4.3 GB dump with 81 million objects
it had 7 GB of private memory when `analyze` ended, 3.1 to 3.6 GB a second later, and
3.1 GB in the end. The desktop app's host does the same.

## Versions

A host ignores notifications, and properties of results and notifications, that it
does not know, as [the analysis report](analysis-report.md#versioning) asks of
every reader of DumpMiner's documents. The engine is strict the other way: it
rejects a parameter it does not know with -32602. A new parameter, method or notification that a host
depends on therefore comes with a new `protocolVersion`, and a host sends only what
the `protocolVersion` it checked defines. The notification name `open/progress` is
reserved for reporting downloads while a dump opens.

## Cancelling and stopping

The notification `$/cancelRequest` with `{"id": <id>}` cancels a request. A
cancelled `analyze` still returns its report, with the rules that did not finish
marked `cancelled`; any other cancelled request fails with the error code
`cancelled`. A request that is cancelled while it waits for the one before it fails
with `cancelled` without being served. Cancelling `open` leaves the engine unable to
open a dump, also after `close`: start another engine.

The engine cancels between steps of its work, so a step inside the DAC can keep
running, or never end. Every host must therefore end the engine process when a
request it cancelled has no answer within 10 seconds, and treat the request as
failed with `engine-crashed`; a host must also bound how long it lets a request run,
because a damaged dump can make the DAC loop. `EngineClient` does the first, with
`EngineLaunch.CancelGracePeriod`. `EngineAnalysis` does the second for `analyze`:
it cancels the request 5 seconds (`EngineAnalysis.LimitGrace`) after
`timeLimitSeconds`, which leaves the engine time to stop the rules itself. The
command-line tool bounds every analysis with `--time-limit`, and the MCP server
every call with `--call-time-limit`.

When its standard input ends, the engine answers the requests it has already read
and exits.

An engine never outlives the process that started it, even when that process is
killed and the engine is busy or stuck in the DAC, so it never reads that its
input ended. On Windows, `EngineClient` puts each engine it starts in a job object
that ends the engine when the starting process ends. On Linux and macOS, the
engine checks twice a second whether its parent process changed, which happens
when the parent ends, and then ends itself.

## Errors

A request that cannot be served gets a JSON-RPC error. For the codes -32602 and
-32000, its `data` is an [error detail](cli.md#errors), with the same `code`,
`message` and `hint` as the command-line tool's error report:

| JSON-RPC code | Meaning |
|---|---|
| -32700, -32600 | The line is not JSON, or not a JSON-RPC request. No `data`. |
| -32601 | The engine does not serve the method. No `data`. |
| -32602 | The parameters are not valid, including unknown properties and an empty `rules` list (`invalid-arguments`). |
| -32000 | The request failed: `dump-not-found`, `dump-unreadable`, `unknown-rule`, `unknown-object`, `unknown-method`, `unknown-type`, `unknown-thread`, `resource-limit`, `cancelled`, `internal-error`, `output-not-writable` for an `extract` folder that cannot take the modules or an `object` or `read-memory` `save` file that exists or cannot be written, or `invalid-arguments` for a second `open`, for a relative `extract` folder, or for `analyze`, `modules`, `extract`, `threads`, `types`, `objects`, `handles`, `finalizer`, `segments`, `strings`, `sync-blocks`, `verify-heap`, `out-of-memory`, `exceptions`, `threadpool`, `timers`, `async`, `object`, `compare-objects`, `stack`, `method`, `decompile`, `metadata`, `usages`, `runtime`, `whatis`, `read-memory`, `roots`, `retained`, `whatif`, `memory` and `census` before `open`, for a `whatif` cut that matches no reference, or for a `read-memory` range to save that the dump does not hold whole. |

When the engine process ends while requests wait for an answer, `EngineClient`
fails them with `EngineCrashedException`: the error code `engine-crashed`, the exit
code, and the last lines the engine wrote to standard error. Those lines can quote
the dump, so the MCP server does not pass them on.

To test how a host handles a failing engine, set one of these variables in the
engine's environment, to a method name or a rule ID. The engine then acts when it
starts to serve a request for that method, or right after it reports that rule's
outcome, as if the next rule had failed it. The command-line tool passes these
variables on to its engines.

| Variable | The engine |
|---|---|
| `DUMPMINER_ENGINE_CRASH_ON` | crashes. |
| `DUMPMINER_ENGINE_HANG_ON` | writes a line that starts with the variable's name to standard error, then stops responding and ignores cancellation. A test can wait for that line to know the request has started. |
