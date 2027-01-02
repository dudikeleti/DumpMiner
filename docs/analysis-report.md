# The analysis report

Every DumpMiner front end reads the same report: the command-line tool's JSON
output, the in-process .NET API, the MCP server, and later the desktop app.
It is a public contract, published as a JSON Schema in
[`schemas/1.3/analysis-report.schema.json`](../schemas/1.3/analysis-report.schema.json).
The schema is generated from the .NET types in `src/DumpMiner.Core/Analysis` and
their documentation, and a test fails if the two drift apart.

## Versioning

`schemaVersion` is `MAJOR.MINOR`. Version 1.0 comes with DumpMiner 2.0, its
first public release, version 1.1 with DumpMiner 2.1, version 1.2 with
DumpMiner 2.2, and version 1.3 with DumpMiner 2.3. A minor version only adds
properties and enum values, and a breaking change needs a new major version. The
0.x versions came before it and could break compatibility in a minor version;
their changes are listed at the end of this page. A property that a minor version
adds can be `null`, so a reader of that version reads an older document, which
lacks the property, as if it were `null`. Sentences, titles, notes and message
templates are not part of the contract and may change in any version; programs
use the codes, kinds, IDs, subjects and evidence links.

A consumer must:

- ignore properties it does not know;
- expect new values in an open enum, one whose schema has
  `"x-dumpminer-open": true`, such as subject kinds, lock kinds, frame kinds,
  reason codes and error codes. A closed enum, such as `status`,
  `verdict.kind`, `role`, `severity`, `confidence` or `outcome`, gets a new
  value only in a new major version;
- expect new evidence kinds, and show the `title` of a kind it does not know;
- treat `problem` as an open set of names.

Each version of each schema is published once, as
`schemas/<schemaVersion>/<name>.schema.json`, and its `$id` is that file's URL,
for example
`https://raw.githubusercontent.com/dudikeleti/DumpMiner/master/schemas/1.3/analysis-report.schema.json`.
So a document's `schemaVersion` names the schema that describes it, and an old
document never points at a newer schema. The file of a released version never
changes. The 0.x schemas are not kept.

In .NET, `AnalysisJsonContext.Default` reads and writes the version
`DumpMiner.Core` was built with and rejects any value it does not know.
`AnalysisJsonContext.Tolerant` reads other minor versions by the rules above:
an unknown value of an open enum becomes that enum's `Unknown` member, evidence
of an unknown kind becomes `UnknownEvidence` with its kind and title, and
unknown properties are skipped. `Unknown` and `UnknownEvidence` are never
written, and a rule that returns them fails. `TolerantJson.For` gives the same
options for another serializer context. It does not check `schemaVersion`; a
caller refuses a document of another major version, a 0.x document too.
[Decision 0015](adr/0015-contract-1-0.md) gives the reasons and the release
steps.

## Conventions

- Property names are camelCase. Enum values are kebab-case strings, never numbers.
- Every property is always present. A property with no value is `null`.
- Addresses are strings: lowercase hexadecimal with a `0x` prefix and no padding,
  such as `0x7f3a2b10`. JSON numbers cannot hold every 64-bit address exactly.
- Durations are in milliseconds.
- Output is bounded: a stack keeps at most its 256 innermost frames, and
  `frameCount` gives its depth. Reading stops at 4096 frames, as in runaway
  recursion or a corrupt stack; `frameCountIsLowerBound` is then `true`.
- Methods are named `Namespace.Type.Method`, without a signature.
- The same dump analysed by the same build on the same machine gives the same
  report, except for `timing`, and for where the DAC and missing module images came
  from (`dac.source`, `dacNotes`, `symbolNotes`), which depends on what the symbol
  cache held. Another computer gives the same report when it has the program's files:
  see [A dump from another computer](dump-access.md#a-dump-from-another-computer).
- Paths in `dump` are absolute paths on the machine that ran the analysis, which
  can include a user name. Review a report before you share it.
- A process can contain more than one .NET runtime. The rules analyse the first
  one, in the order of `dump.runtimes`, that could be opened, and the verdict
  then says so (see [Verdict](#verdict)).

## Structure

| Property | Content |
|---|---|
| `schemaVersion` | The version of this format. |
| `tool` | Name and version of the tool that wrote the report. |
| `dump` | The dump's operating system, architecture and .NET runtimes, and whether the code of the program's own assemblies can be read (`programFiles`), as `dumpminer info --json` shows them. |
| `status` | `complete`; `partial` when a rule failed, was cancelled or was inconclusive, or a runtime in the dump could not be opened; `failed` when nothing could be analysed. |
| `verdict` | The conclusion in one or two sentences, and the findings it rests on. |
| `findings` | What the rules found, in the order the rules ran. |
| `links` | Cause-and-effect links between findings. |
| `evidence` | The evidence that findings cite, keyed by ID (`E1`, `E2`, ...). |
| `rules` | One entry per selected rule, with its outcome, including the problems it ruled out. |
| `timing` | Time to open the dump, to the first finding, to the first verdict, in total, and per rule (`ruleMs`, keyed by rule ID, for the rules that ran). |

## Findings

A finding is one problem or fact, reported by one rule (`ruleId`, such as
`DM0001`). Rule IDs are stable: a published ID always means the same check.
`problem` names the kind of problem (`deadlock`, `memory-growth`, ...); each
rule detects exactly one kind.

Three independent scales describe a finding:

| Scale | Values | Meaning |
|---|---|---|
| `role` | `cause`, `mechanism`, `symptom`, `contributing`, `separate`, `info` | The part the finding plays in the failure. |
| `severity` | `critical`, `high`, `medium`, `low`, `info` | How much harm the problem does. |
| `confidence` | `high`, `medium`, `low` | How strongly the evidence supports it. `high` means the evidence proves it, such as a cycle in the lock wait-for graph. `medium` means strong indicators with at least one alternative not excluded. `low` is a heuristic match. |

`message.text` is the finding as a sentence, rendered from `message.template`,
one of the rule's templates (`messageTemplates` in the rule catalog). In the
template, `{0}`, `{1}`, ... stand for `message.arguments` in order, and `{{` and
`}}` for literal braces. Each argument is a value with the evidence that shows
it, so a viewer can split the text by the template and make every noun in the
sentence open its evidence. A rule whose wording depends on what it found uses
another template for it, never a longer argument.

`subjects` name what the finding is about in a form a program can compare:

| Kind | `id` |
|---|---|
| `thread` | Managed thread ID, such as `4` |
| `type` | Full type name |
| `method` | `Namespace.Type.Method`; an async method or iterator by the name it was written with, such as `Shop.Notifier.OnShipped`, not the `Shop.Notifier+<OnShipped>d__0.MoveNext` that stacks show |
| `object` | Object address |
| `field` | `Namespace.Type.Field` |
| `module` | Module file name |
| `trace` | W3C trace ID, 32 lowercase hex digits, such as `4bf92f3577b34da6a3ce929d0e0e4736` |

Rules do not name traces themselves. After a rule finds its problem, DumpMiner
adds to each of its findings the traces that the finding's threads were working
for. It takes the finding's threads in order: first its `thread` subjects, then
the threads of the `thread-group` evidence it cites. For each thread it reads
the `System.Diagnostics.Activity` current on it (`Activity.Current`). It adds
the trace as a `trace` subject and the activity as `activity` evidence. A trace
is added once, with the activity of the first of its threads, and a finding
gets at most 16. A tracing system that uses W3C trace context, such as
OpenTelemetry, finds the trace by this ID, so a finding can be matched to the
traces and logs of the work its threads were doing.

A finding without traces does not mean its threads were doing no traced work.
No trace is added for:

- a dump without the managed heap, such as a minidump, or an activity that
  cannot be read from the dump;
- threads that a finding names only in other evidence, such as a lock table,
  an exception or the crash;
- async calls that wait: their activity is kept with the call, not with a
  thread, and DumpMiner reads only what threads hold;
- activities with hierarchical IDs, which have no W3C trace ID;
- threads with three async locals or fewer on .NET 6 and earlier, which keep
  them in fields DumpMiner does not read;
- .NET Framework processes, whose threads keep `Activity.Current` elsewhere.

Only the IDs, operation name and start time are read. Display names, tags and
baggage are not: they can hold request data, such as URLs and user IDs, and
the tracing system has them under the same trace ID. An operation name is
usually fixed, but a program can build it from request data.

`doubt` says, in a sentence or two, what keeps a finding's confidence below
`high`: what one dump cannot show, such as whether a program keeps objects alive
on purpose, or what the rule could not read. It is `null` for a `high` finding,
and from rules that do not say. The verdict uses the doubt of the finding it
names.

`notChecked` lists problems the finding could also be that its rule did not
check, and why, so a program can tell a stronger finding that was ruled out
from one that was not looked at without reading `message.text`. An empty list
means the rule names no such problem; it does not rule any other problem out.
Nor does a rule in `rules` with the same `problem` decide an item of
`notChecked`: DM0003 looks for threads that wait for each other, so it does not check
a UI thread's deadlock on its own queue. For example, DM0006 reports a UI thread
blocked on a task with severity `high`. That thread is also deadlocked when the task needs a
callback queued to it, which only the heap shows. On a minidump the finding has
`"notChecked": [{ "problem": "deadlock", "reasonCode": "heap-not-in-dump" }]`;
on a full dump where the queue holds no such callback, it is `[]`.

`problem` is a name from the same set as a finding's own `problem`. The
`reasonCode` values:

| `reasonCode` | Meaning |
|---|---|
| `heap-not-in-dump` | Same as in `rules[].reasonCode`: a new dump that includes the heap can decide. |
| `synchronization-context-not-found` | The thread's `Thread` object, which holds its synchronization context, was not found, or its fields are not the ones DumpMiner reads or cannot be read. |
| `no-synchronization-context` | The thread has no synchronization context, so there is no queue to read. A continuation queued through a context the thread had before, such as one an `await` captured before the code removed it, is not seen. |
| `waiter-not-on-stack` | The thread's stack does not show the task it waits for together with the waiter `Task.Wait` or `Task.WaitAll` registers on it, as while `Task.Wait` still spins before it registers the waiter. A dump taken a moment later can decide. |
| `unsupported-synchronization-context` | DumpMiner does not read the queue of this kind of synchronization context. |
| `search-limit` | What the check must read is larger than DumpMiner reads. |

`links` connect findings: `{ "from": "F2", "to": "F1", "relation": "causes" }`
means F2 causes F1. `contributes-to` means it makes F1 worse or more likely.

## Evidence

Evidence is data from the dump that a viewer can render on its own. Every item
has a `kind` and a one-line `title`; a consumer that does not know a kind shows
the title.

| Kind | Content |
|---|---|
| `thread-group` | Threads with identical stacks, the stack, and a `stackSignature` that is the same for the same stack in another dump of the same code. A single thread's stack is a group of one. |
| `exception` | A managed exception, its stack, inner exceptions, and the thread it was thrown on. When the dump shows the thread running the handler of a catch clause for it, `caughtBy` gives that clause: the method and its `methodDesc`, the type it catches, its try and handler ranges as IL offsets, where the exception passed through the try block (`passedAt`) and where the thread runs in the handler (`runsAt`), both where the method's IL-to-native map starts that statement, with that line's `source`, or a `sourceNote` that says why it is not known; for a clause with a filter, C#'s `when`, `filterOffset` is where the filter starts, and the type is the one that the filter checks first. `keptStack` is the part of the stack that .NET kept as text when the exception was thrown again or came from another process, which comes before `frames`: its `lines` as `Exception.StackTrace` has them, at most the innermost 256 of `lineCount`, and `thrownIn`, the method that threw as the text names it. .NET 11 keeps the whole stack of a static constructor's exception so, and `frames` is then empty. `innerExceptionCount` says how many exceptions an `AggregateException` holds when there are more than one; `innerException` is the first. When the thread runs a `finally` block for the exception, on the way to the catch block that takes it, `runsFinally` gives that block in the same way, with the method that catches the exception in `catchMethod`. `faultingValue` says [what was null or zero](#what-was-null-or-zero) at the statement that threw it; null when the exception tells of no missing value, or the dump does not show which it was. |
| `lock-table` | Locks, their owners and their waiters. `sync-block` is a monitor on .NET 10 and earlier; `threading-lock` is a `System.Threading.Lock`, which also backs `Monitor` from .NET 11. |
| `object-path` | A chain of references from a GC root to an object, and a `signature` of that chain without addresses, used to compare dumps: the root's kind and name (not the thread, for a stack) and the steps' types, computed as an [owner signature](retained-report.md#signatures). The stack of a thread that runs no managed code is not a root ([`stack`](cli.md#stack-dump---thread-id)). |
| `counter` | One measured value with a unit (`count`, `bytes`, `milliseconds`, `percent`). A counter of objects lists them in `objects`, up to the first 20 by address, each to open or to give to SOS's `dumpobj`: the timers' objects, the unobserved faulted tasks, an event's subscribers, the objects of a type in the finalization queue and the HttpClient handlers a rule counts; `null` where the counter counts no objects. A counter of native allocations lists them in `allocations`, up to the first 20 by address, each with `start` (where the allocation starts, the allocator's header included), `address` (the address the allocator handed out to the program) and `sizeBytes`; `null` where the counter counts no allocations. |
| `async-calls` | Calls of an async method that wait for a task: the `method`, how many calls wait (`count`), and up to the first 100 of them by address (`calls`), each by the object that holds the call (the box of its state machine, or for a method that .NET 11's runtime async runs, the object that keeps its locals), what it `awaits` (a task, or the source of a `ValueTask`), and the await it `waitsAt`: its state machine's `state`, the IL offset in `MoveNext` where the method stores that state before it waits (`ilOffset`, null when that IL cannot be read, as when the dump lacks the module's image and no file of the same build is found, or holds no such store), and the await's `source` line from the module's PDB, or why it has none (`sourceNote`); for a method that runtime async runs, `state` is the number the runtime gave the await and `ilOffset` is in the method itself; `waitsAt` is null when the call's state cannot be read. |
| `gc-state` | Server or workstation GC, the number of heaps, and the size of each generation. |
| `activity` | The `System.Diagnostics.Activity` current on a thread: `traceId`, `spanId`, `parentSpanId` (null when not known, as for an activity that starts its trace), `operationName` (as the program set it, so untrusted, at most 256 characters; for an ASP.NET Core request it is `Microsoft.AspNetCore.Hosting.HttpRequestIn`), `startTime` (when the activity started, in UTC, with offset `+00:00`; null when not known), and the `thread`. |
| `crash` | What the dump records about the crash it was written for: the OS thread, the signal of an ELF core or the exception code of a minidump, `unhandled`, whether the runtime marked the thread's exception unhandled (from .NET 11), `signalCode` (the signal's `si_code` from an ELF core: above 0 for a fault the kernel raised, 0 or below when a process sent it; null otherwise), `faultAddress` (the address the faulting instruction accessed, in hex: an ELF core's `si_addr` of a `SIGSEGV` or `SIGBUS` the kernel raised, or a minidump's address of an access violation or an in-page error; null otherwise), `faultAccess` (`read`, `write` or `execute`, for a minidump's access violation or in-page error, and for a Linux page fault whose signal frame the thread's stack holds; null otherwise), `instructionAddress` (the instruction that raised it, in hex: a minidump's exception address, or `si_addr` of a `SIGILL` or `SIGFPE`; null otherwise) and `recordedIn` (for a crash in native code, where the record was read: `dump-file`, the dump's own crash record, or `thread-stack`, the record the operating system saved on the thread's stack when it dispatched the fault, which the crash dumps the runtime writes on Windows hold although the dump file has no record; null otherwise). Windows records an access to an address that no process can use as a read of `0xffffffffffffffff`; `fault` of the `fatal-error` evidence gives the address the instruction used. DM0002's crash record leaves the last five null. |
| `fatal-error` | How the runtime ended the process without an exception that code threw: `error` (`stack-overflow`, `fail-fast` or `native-crash`), the `thread` (null for a thread that runs no managed code) and its `osThreadId`, `recursion` (for a stack overflow, the methods that called each other, in the order they call each other; one method when it called itself), `recursionSource` (where `recursion` was read: `stack-walk`, from the thread's frames, or `return-addresses`, from return addresses into managed code on the thread's stack when the stack walk stopped before the recursion; null when `recursion` is empty), `returnAddresses` (for `return-addresses`, how many return addresses in a row return into the recursion's methods: one for each call it made; null otherwise), `message` (the message given to `Environment.FailFast`: text the program wrote, so untrusted, at most 4,096 characters; null when there is none or the dump does not hold it), `nativeMethod` (the method through which managed code called the native code that crashed, such as a P/Invoke method), `caller` (the managed method that called `Environment.FailFast` or the native code), `faultLocation` (for a crash in native code, the instruction that faulted: `address` in hex, `module` (its file name; null outside every module), `function` (the function that holds it, named by the module's symbols or exports as `stack` names native frames; null when none is known), `offset` (in `function`, or in `module` when `function` is null) and `inRuntime` (whether `module` is the .NET runtime's own code, such as coreclr or its JIT compiler); null when not known, and for an abort), `duringGarbageCollection` (for a crash in the runtime's own code, or a fatal error the runtime raised without a crash record, whether a garbage collection was in progress when the dump was written; null otherwise and when not known), `abortMessage` (for an abort, the message glibc recorded before it aborted, such as `free(): double free detected in tcache 2`: text from the dump, so untrusted, at most 4,096 characters; null when there is none or the dump does not hold it) and `fault` (for a crash in native code on x64 Windows or Linux, what the registers of the code that faulted show; null otherwise): `registersFrom` (`exception-dispatch`, the `CONTEXT` Windows saved on the thread's stack; `signal-frame`, the Linux signal frame; `crash-record`, the thread context of a minidump's exception record; null when none was found) and `contextAddress` (where on the stack, in hex), `instruction` (the instruction that faulted: `address`, `bytes`, `text` as WinDbg writes it and `codeFrom`, `dump` or `file` when the dump does not hold the code and a file of the same build does; null when it was not decoded, as for a jump to an address with no code), `operands` (its memory operands: `text`, the computed `address`, `size` in bytes, `access` (`read`, `write` or `read-write`), the `registers` it used with their values, and `faulted`), `address` (the address that could not be accessed: `address`, `kind` (`near-null`, `non-canonical`, `not-mapped`, `reserved`, `stack-guard`, `read-only`, `not-executable`, `no-access`, `mapped` or `not-known`), `from` (`record`, or `instruction` when the record gives none), `meanings` (what is there, as `whatis` says it) and `protection` (what the dump's memory map says the committed memory there allows, as `r-x`; null when not known)), `registers` (the general-purpose registers in WinDbg's order: `name`, `value` and `pointsTo`, what the value points to), `pointerOrigin` (a managed argument or local that holds the value of a register the faulting operand used: `register`, `value`, `frame` (as `stack` numbers frames), `method`, `isArgument`, `name`, `index` and `type`; null when none does, and `limits` says why), `call` (for a jump to an address with no code, or a Windows Control Flow Guard check that failed, the call that went there: `address`, `location`, `text`, `slot` (the memory it read the target from) and `registers`), `guardCheckedTarget` (for a fault in Windows Control Flow Guard's check of an indirect call, the address the call was to go to, at which the guard's bitmap shows no code; null otherwise), `explanation` (sentences that say why the instruction faulted, or, for an exception that code raised, what it is) and `limits` (what could not be read, and why); and for an exception that code raised rather than an instruction that faulted, for which no instruction is decoded: `cxxException` (a C++ exception, `0xe06d7363`: `types`, the types a `catch` clause can take it as, the thrown type first, as the throwing module's run-time type information names them; `message`, what `what()` returns for a `std::exception`, text from the dump, so untrusted, null when it is not one or the dump does not hold it; `module`, the module that threw it; `thrownAt`, the frame that threw it, as `faultLocation` names it, null when the stack no longer holds it; and `objectAddress`), `failFast` (a fail-fast, `0xc0000409`: `code`, the reason code, and `name`, its name in the Windows SDK, such as `FAST_FAIL_STACK_COOKIE_CHECK_FAILURE`, null for a code it does not know) and `heapFailure` (a damaged heap, `0xc0000374`, from the heap's own report of the failure: `type`, as the debugger's `!heap` names it, such as `HEAP_FAILURE_BUFFER_OVERRUN`; `heap`, `block`, and `blockBefore` and `blockAfter`, the nearest blocks the heap could still read, null when it reported none); each is null otherwise. For an unhandled C++ exception in a dump without an exception record, `recordedIn` of the `crash` evidence is `thread-stack`: the record was read from the stack memory of the thread whose stack shows Windows' `UnhandledExceptionFilter`. |
| `il-check` | The check of a method's IL, as `dumpminer method` makes it: the `method`, whose IL it is (`origin`: `module`, `profiler` or `rejit`, with `rejitId`), the `problems` the runtime meets, each with its IL offset, `effect` (`rejected`, `unresolved`, `throws` or `type-unsafe`), code, message, the types found and expected, the token and the exception the runtime throws, how many problems are only `unverifiable`, as compilers emit for unsafe code, and the `limits` of the check. |
| `value-comparison` | How many other live objects of a type are without the value whose absence an exception was thrown for, or how many elements of an array or a list, and what those have in common that the others do not ([other objects without the value](#other-objects-without-the-value)). |
| `member-usage` | The code that sets the field whose value was missing, or leaves it without one, and the code that uses the field, or the result of the method, without a check ([code that sets and uses a value](#code-that-sets-and-uses-a-value)). |

### What was null or zero

A `NullReferenceException` does not say which reference was null. For it, and for
an `ArgumentNullException`, a `DivideByZeroException` and the
`InvalidOperationException` of an empty `T?`, `faultingValue` of the exception
does:

| Property | Meaning |
|---|---|
| `missing` | `null` or `zero`. |
| `expression` | The expression that held it, much as the source writes it: `order.Customer`. |
| `method`, `source` | The method whose statement used it, and where in the source. The method can differ from the frame's: the compiler can put the code of a small method into its caller. |
| `sources` | The places that held it, from the one that the statement used back to where it came from, as far as the dump tells. Each has a `kind` (`field`, `static`, `element`, `argument`, `local`, `captured`, `return` for what a method returned, `cast` for an `as` of an object of another type), its `name`, the `property` when the code read the field through one of another name, the `method` of a variable, and the `holder`, the object whose field it is. |
| `from` | The expression that the last of them got it from, when the dump does not tell which part of that was missing; else null. |
| `basis` | What shows it: `read` (the dump still shows the expression null or zero), `instruction` (the instruction that failed got its null or zero from where the expression reads it), `exception` (the exception says that a value was refused, and only this one can be meant), `only-candidate` (nothing else in the statement can throw this exception). |
| `setSince` | Whether the expression has a value in the dump, so that the program wrote one after the exception was thrown. |

It says what the dump shows, and not whose mistake it is. Where the dump leaves
more than one value possible, `faultingValue` is null, never a guess. `eval`
[measures](cli.md#eval-corpus) how often it is right.

DumpMiner reads the machine code of x64 processes only. In the dump of an Arm64
process, such as any on a Mac with Apple silicon, the values and the IL must do
without it, and `faultingValue` is null far more often: in the crashes that
DumpMiner is tested with, about one in six is named there, and more than nine in
ten on x64. What follows from it, DM0015 and DM0016, is then missing too.

How often it can tell also depends on what the dump holds. A heap dump tells most.
Those that .NET 8 and .NET 10 write on Windows lack most of the machine code, so less
is named there when the code is optimized. A minidump has no objects and only some of
the types, and one of Windows has little of the code as well: for optimized code it
leaves `faultingValue` null in most crashes. To see what was null, write a dump with
the heap.

### Other objects without the value

When what was null or zero was a field of an object or an element of an array or a
list, [DM0015](rules/DM0015.md) counts how many others are without the value too.
Its evidence, `value-comparison`:

| Property | Meaning |
|---|---|
| `missing` | `null` or `zero`. |
| `field`, `property` | The field, `Namespace.Type.Field`, and the property the code read it through when that has another name. For elements, `field` is the name of the array or the list. |
| `type`, `compared` | What was compared: the objects of this very `type` (`type`), those of the types that derive from it too, when the dump does not show which object the code used (`derived-types`), or the elements of one array or list (`elements`). |
| `count`, `countMissing`, `countNotRead` | How many live objects there are, how many of them are without the value, and of how many the dump does not hold the field. These are counts of all of them, never of a sample. |
| `used` | The objects whose field the code read; empty when the dump does not show them. |
| `traits` | What nearly all the objects without the value have in common and hardly any of the others do, at most three, the most telling first: the `field`, the `kind` of what they share (`value`, `null`, `type` for an object of one type, `empty`, `negative`), the `value` or the type itself, how many objects without the value have it (`count`), how many of the others do (`countOfOthers`), and whether the one that the code used does (`used`). |
| `noTraits` | Why nothing in common was looked for: `too-few-objects` to tell it from chance, `all-missing`, `set-since`, or `elements`; null when it was looked for. |
| `query` | The [heap query](heap-queries.md) that lists the live objects without the value. |

### Code that sets and uses a value

When what was null or zero came from a field or was returned by a method,
[DM0016](rules/DM0016.md) searches the program's code for it. Its evidence,
`member-usage`, holds one `usage`, and the report of
[`dumpminer usages`](cli.md#usages-dump-member) lists them as `members`:

| Property | Meaning |
|---|---|
| `member`, `kind`, `parameters` | The field or the method, `Namespace.Type.Name`, with the property's name for the field behind an automatic one; whether it is a `field`, a `static` field or a `method`; and for a method the types of its parameters. |
| `module`, `metadataToken` | The module that defines it, and its token there. |
| `type`, `missing` | The type of the value, and what it is when there is none: `null`, or `zero` for a number; null for a value that needs no check, such as a `bool`, whose `uses` are null. |
| `sets` | The places that store to the field, those that store null or zero first; `countClearing` says how many do. Each gives the `expression` it stores (null when another method stores through the field's address), whether that is always null or zero (`clears`), whether it is in a constructor (`inConstructor`), and the `parameter` it hands on as it came. Null for a method. |
| `creations` | The places that make an object and leave the field without a value: neither the constructor nor the method that calls it stores one, on `sometimes` only some of the ways through the method. Null for a method, a static field and a field of a struct. |
| `uses` | The places that need the value, on a way through the method on which nothing found out whether there is one. Each gives the `expression`, how it needs the value (`kind`: `dereferenced`, `divided`, `unwrapped` for a `T?`, `passed` to a method that needs it) and the `target` that it asks for or passes the value to. The statement that threw is not among them. |
| `countReaders`, `notFollowed` | How many methods read the field or call the method, with a check or without, and which of them have no code to read or too many ways through them to follow. |
| `countModules`, `modulesNotRead` | How many modules were searched, and those that could name the member and whose code neither the dump nor this machine has. |

Each place gives the `method` as the source has it, its `module`, `metadataToken`
and `ilOffset`, and the line in `source`. Each list has its `total`; the evidence
holds the first 20 places of each. This says what the code does, and not what the
program did.

## Rule outcomes

Every selected rule appears in `rules`, whether or not it found anything. A
problem that was looked for and not found is a result, not an absence. Rules
the caller did not select, such as with `--rule`, are left out.

| `outcome` | Meaning |
|---|---|
| `found` | The rule found its problem; `findingIds` lists the findings. They can include findings of rules that ran earlier, when those already report part of what this rule found and it does not report it again; `message` then says what they report of this rule's problem. |
| `ruled-out` | The rule looked and showed that the problem is not there; `message` says why, and `evidenceIds` and `subjects` show what was examined. |
| `not-applicable` | The problem cannot occur in this dump, for example because a feature it needs is not in use. A rule that did not look for its problem is never `not-applicable`. |
| `inconclusive` | The rule found nothing, but the dump does not hold all the heap or memory data it reads, or the rule does not read this runtime's data, so the problem is neither confirmed nor ruled out. `reasonCode` says which. |
| `failed` | The rule threw an error, the engine process running it crashed (`reasonCode` `engine-crashed`), or DumpMiner ran out of memory while it ran (`resource-limit`). Its problem is neither confirmed nor ruled out. |
| `skipped` | The rule was not run: its cost is above the limit the caller set, or no runtime in the dump could be opened. |
| `cancelled` | The analysis stopped before the rule finished: the caller cancelled it, or `reasonCode` says why. |

A `message` rounds the sizes it states, as findings do; `exactMessage` is the
same sentence with each size to the byte, and `null` when the message states no
size. A `counter`'s `title` and `exactTitle` are the same pair, and so are a
finding's message argument's `text` and `exactText`.

`notable` is a fact that a rule saw while it ruled its problem out, and that a
reader should know before taking the dump for a healthy one: DM0102 gives [what
holds most of the live heap](rules/DM0102.md#memory-that-no-single-root-holds), and DM0010
the [async calls that wait](rules/DM0010.md#async-calls-that-wait-when-nothing-is-found).
It is part of `message` too, and the verdict repeats it when there are no
findings; it is `null` for every other rule run.

`reasonCode` gives the cause for programs. It is `null` for `found`,
`ruled-out` and `not-applicable`, and for a `failed` or `cancelled` rule unless
it gives the cause: `null` on a `failed` rule means the rule threw, and on a
`cancelled` rule that the caller cancelled the analysis, which the caller
already knows.

| `reasonCode` | Meaning |
|---|---|
| `cost-limit` | The rule's cost is above the limit the caller set. |
| `no-runtime` | No .NET runtime in the dump could be opened. |
| `heap-not-in-dump` | The dump does not hold the whole managed heap, or was written during a garbage collection, so a heap walk can miss objects or references. A new dump that includes the heap can decide. |
| `heap-contents-partial` | A heap walk sees every object and reference, but the dump lacks the contents of some objects, such as parts of large arrays that were never written. macOS dumps leave such pages out, so capturing the dump again does not help. |
| `dump-damaged` | The dump opened, but part of what it should hold is lost: no object can be read in a stretch of its heap, or it lacks threads that the runtime counts, the memory of their stacks, or the runtime's records of a part of the heap, of its GC handles, of a module or of the types of its own library. A file that was copied in part, or whose disk had an error, is like this. `message` says what is lost. Copying the file again from where it was written can help. |
| `image-not-found` | On `inconclusive`: neither the dump nor this machine has a file of the program, whose code or names the rule reads to tell a problem from what is no problem; `message` names the file. `--program` names the folder with the program's files. DM0003, DM0004, DM0005, DM0006, DM0010, DM0014, DM0015, DM0016, DM0100 and DM0105 can give it, and any other rule when a file of .NET itself is missing, by whose names it goes. |
| `memory-map-not-in-dump` | The dump does not describe the process's address space, only the memory it saved, such as a Windows minidump written without the memory information list. A dump that includes the heap can decide. |
| `memory-not-in-dump` | The dump leaves out the process's private memory, such as a Linux or macOS dump written without the heap. A dump that includes the heap can decide. |
| `runtime-not-supported` | On `inconclusive`: the rule does not read this runtime's data, such as .NET Framework's thread pool, so it did not look for its problem; `message` says what it does not read. Another dump of the same process cannot decide. DM0007, DM0010 and DM0106 give it on .NET Framework. |
| `platform-not-supported` | On `inconclusive`: the rule needs what DumpMiner reads in x64 dumps of Windows and Linux only, such as a thread's native frames; `message` says what. Another dump of the same process cannot decide. DM0005 and DM0011 can give it on macOS and Arm64. |
| `time-limit` | On `cancelled`: the analysis ran out of the time the caller or the server allowed, such as `analyze --time-limit` or the MCP server's `--call-time-limit`, while the rule ran or before it started. A larger limit can decide. On a small dump, a rule cut off this way is likely stuck in the runtime's DAC on a damaged dump. |
| `engine-crashed` | The engine process that analysed the dump crashed, usually because the runtime's DAC crashed on a damaged dump. On `failed`: the rule was running. On `cancelled`: the rule never started. Analysing again without the rule that was running may check the others. |
| `resource-limit` | On `failed`: DumpMiner ran out of memory, or of stack space, while the rule ran. This is a limit of the machine, not a bug, and the verdict says so; analysing the dump on a machine with more memory can check the rule. |

Rules that only read thread stacks (cost `stacks`) run before rules that walk
the heap (cost `heap`), so a first verdict is available early. `timing.firstVerdictMs`
records when.

### When the dump lacks part of the heap

A dump can open without error and still lack the heap: a mini or triage dump, or
a dump written without the heap, holds the threads but few or no objects. A rule
that finds nothing in such a dump has not shown that its problem is absent. Each
runtime in `dump.runtimes` records what the dump holds:

- `managedHeapCoverage`: the share of the heap's object bytes that the dump
  holds, from 0 to 1. It is 1 only when the dump holds them all.
- `managedHeapWalkable`: whether a heap walk sees every object and every
  reference. A dump written during a garbage collection is not walkable, even
  when it holds the whole heap.

Each rule declares what it must read before it can rule its problem out (its
`heapAccess` in the rule catalog): `none` (runtime state, thread stacks and the
exception each thread is throwing), `objects` (which objects exist, their
types, sizes and references; needs a walkable heap) or `contents` (also string
text and the elements of arrays of values; needs coverage 1). When the dump does
not hold it, a rule that finds nothing is `inconclusive`, never `ruled-out`. A
rule still reports what it finds, because what is in the dump is real; a rule
whose findings rest on counts or sizes reports `inconclusive` instead, because
totals over part of the heap would mislead.

A dump can also hold all of the heap by its own lists, and still have lost part of
it: a file that was copied in part reads as zeros where the copy left something
out. `managedHeapWalkable` does not tell, since only a walk of the heap finds it.
Where the runtime's record of a type is lost, no object of that type can be read either,
and where its record of a part of the heap is lost, none in that part or in those behind it.
No rule that walks the heap then rules its problem out: one that finds nothing gives
`dump-damaged`, and so do the reports that count its objects, such as `types` and
`retained`. One loss has no trace: where a
reference reads as null although it was not, as in a static field, nothing shows that
an object was there, and what only it held is missing from the live objects.

The memory of the threads' stacks can be lost while the heap is whole: a Linux core has
them after the heap, so they are the first to read as zeros when a copy stopped early.
What only a stack held then looks like garbage, and what a thread ran or waited for is
not known, so the rules that read stacks give `dump-damaged` too.

A leak that the rest of the heap shows is still reported, but what is lost can also make
a problem appear: objects look leaked when the list that holds them is lost, and a wait
looks endless without the thread that is about to end it. So when the heap or the stacks
are damaged, each finding of a rule that walks the heap has one level less confidence than
in a whole dump, and `doubt` names what is lost. The findings of DM0010, DM0105 and DM0106,
which say that something is not there, have low confidence in any damaged dump. DM0015
gives none when objects are lost, since it counts all of a type.

## Verdict

The verdict is built from the findings by fixed templates, never by a model.

| `kind` | When |
|---|---|
| `diagnosed` | A finding with role `cause` has high confidence. When some rules did not decide, because they were `inconclusive`, `failed` or `cancelled`, the text also says how many checks did not decide and why, and, when it helps, what can decide: a dump that includes the heap, a longer time limit, or leaving out the check that stopped the engine, which it names by its title. It names the rules that failed by ID. |
| `inconclusive` | There are findings, but no cause with high confidence. The text names the best candidate, as the likely cause when it is a cause and as the best lead otherwise, with what keeps it from being proven; when every finding has role `info`, it gives the fact worth knowing instead, as one to check, and the kind stays `inconclusive`, never `no-findings`, because a rule found something. Either way it adds the checks that did not decide, as for `diagnosed`. Or there are no findings, but some rules were `inconclusive`, `failed` or `cancelled`, and the text says what the dump lacks, which checks could not be done because they do not read the dump's runtime, or what stopped the rules, naming the time limit when it was that, and what can decide. When more than half of the rules did not decide, the text opens with why rather than with "No known problem was found": that the dump cannot answer most checks, or the checks, when what it lacks kept them from deciding, as a minidump does; that the time limit stopped most checks, or every check; otherwise that most checks could not decide, or that no check could. |
| `no-findings` | No rule found its problem, and every rule that ran decided: none was `inconclusive`, `failed` or `cancelled`. Rules that are `skipped` or `not-applicable` still allow it, and the text counts them apart from the checks that ruled their problem out. This is not a clean bill of health: the text says what was ruled out and what was not checked, and first a fact that a check saw while it ruled its problem out and that a reader should know, such as [what holds most of the heap](rules/DM0102.md#memory-that-no-single-root-holds). The same fact follows the reason when some checks did not decide and there are no findings. |
| `not-analyzed` | Nothing could be analysed, for example because no .NET runtime in the dump could be opened. |

When the process loaded more than one .NET runtime, the text of every verdict
but `not-analyzed` ends with the runtime the rules checked, and, for each other
runtime, that the rules do not check it or, when it could not be opened, why,
as its `errorCode` says. A runtime that could not be opened makes `status`
`partial`, but does not change the verdict's `kind`: the rules decided what they
checked. For example, a dump of IIS Express hosting an ASP.NET Core app in
process ends with: "The rules checked only .NET 8.0.34. The process also loaded
.NET Framework (file version 4.8.10008.0), which has no managed heap that
DumpMiner could read: either it was loaded but not started, or not finished
starting, when the dump was written, or the dump lacks or damages its memory."

## Other JSON documents

Other documents share the report's `schemaVersion` and conventions:

- the rule catalog, written by `dumpminer rules --json`
  ([`rule-catalog.schema.json`](../schemas/1.3/rule-catalog.schema.json));
- the dump information, written by `dumpminer info --json`
  ([`dump-info.schema.json`](../schemas/1.3/dump-info.schema.json));
- the module report, written by `dumpminer modules --json`
  ([`module-report.schema.json`](../schemas/1.3/module-report.schema.json), described in
  [Extracting modules](modules.md));
- the error report, written instead of JSON output when a command cannot run
  ([`error-report.schema.json`](../schemas/1.3/error-report.schema.json));
- the explanation, written by `dumpminer explain --json`
  ([`explanation.schema.json`](../schemas/1.3/explanation.schema.json), described in
  [Explanations by a language model](ai.md#output));
- the memory report, written by `dumpminer memory --json`
  ([`memory-report.schema.json`](../schemas/1.3/memory-report.schema.json), described in
  [Memory composition](memory.md));
- the diff report, written by `dumpminer diff --json`
  ([`diff-report.schema.json`](../schemas/1.3/diff-report.schema.json), described in
  [Comparing dumps](diff.md#the-report));
- the retained report, written by `dumpminer retained --json`
  ([`retained-report.schema.json`](../schemas/1.3/retained-report.schema.json), described in
  [Retained size and owners](retained-report.md));
- the thread report, written by `dumpminer threads --json`
  ([`thread-report.schema.json`](../schemas/1.3/thread-report.schema.json), described in
  [the command-line tool](cli.md#threads-dump)), whose groups are `thread-group`
  evidence;
- the stack report, written by `dumpminer stack --json`
  ([`stack-report.schema.json`](../schemas/1.3/stack-report.schema.json), described in
  [the command-line tool](cli.md#stack-dump---thread-id));
- the lock report, written by `dumpminer locks --json`
  ([`lock-report.schema.json`](../schemas/1.3/lock-report.schema.json), described in
  [the command-line tool](cli.md#locks-dump)), whose locks are the entries of
  `lock-table` evidence;
- the type report, written by `dumpminer types --json`
  ([`type-report.schema.json`](../schemas/1.3/type-report.schema.json), described in
  [the command-line tool](cli.md#types-dump));
- the object list, written by `dumpminer objects --json`
  ([`object-list-report.schema.json`](../schemas/1.3/object-list-report.schema.json), described in
  [the command-line tool](cli.md#objects-dump---type-name-objects-dump---min-bytes-n));
- the heap query report, written by `dumpminer query --json`
  ([`heap-query-report.schema.json`](../schemas/1.3/heap-query-report.schema.json)),
  the field list, written by `dumpminer fields --json`
  ([`field-list-report.schema.json`](../schemas/1.3/field-list-report.schema.json)),
  and the query catalog, written by `dumpminer queries --json`
  ([`query-catalog.schema.json`](../schemas/1.3/query-catalog.schema.json)), all
  described in [heap queries](heap-queries.md), with the format of the query
  itself ([`heap-query.schema.json`](../schemas/1.3/heap-query.schema.json));
- the object report, written by `dumpminer object --json`
  ([`object-report.schema.json`](../schemas/1.3/object-report.schema.json), described in
  [the command-line tool](cli.md#object-dump-address));
- the string report, written by `dumpminer strings --json`
  ([`string-report.schema.json`](../schemas/1.3/string-report.schema.json), described in
  [the command-line tool](cli.md#strings-dump));
- the sync block report, written by `dumpminer sync-blocks --json`
  ([`sync-block-report.schema.json`](../schemas/1.3/sync-block-report.schema.json), described in
  [the command-line tool](cli.md#sync-blocks-dump));
- the heap verification report, written by `dumpminer verify-heap --json`
  ([`heap-verification-report.schema.json`](../schemas/1.3/heap-verification-report.schema.json), described in
  [the command-line tool](cli.md#verify-heap-dump));
- the out-of-memory report, written by `dumpminer out-of-memory --json`
  ([`out-of-memory-report.schema.json`](../schemas/1.3/out-of-memory-report.schema.json), described in
  [the command-line tool](cli.md#out-of-memory-dump));
- the method report, written by `dumpminer method --json`
  ([`method-report.schema.json`](../schemas/1.3/method-report.schema.json), described in
  [the command-line tool](cli.md#method-dump-address)), whose `method` is a method reference: name, signature, module, metadata token and method descriptor;
- the decompile report, written by `dumpminer decompile --json`
  ([`decompile-report.schema.json`](../schemas/1.3/decompile-report.schema.json), described in
  [the command-line tool](cli.md#decompile-dump-target)): what the target was found to be, where the module's image came from, the decompiler, and the C# or the project written;
- the metadata report, written by `dumpminer metadata --json`
  ([`metadata-report.schema.json`](../schemas/1.3/metadata-report.schema.json), described in
  [the command-line tool](cli.md#metadata-dump-target)): a module's identity, references and types, or one type's members, with their tokens, C# declarations and attributes, and the method tables and method descriptors the runtime made for them;
- the member usage report, written by `dumpminer usages --json`
  ([`member-usage-report.schema.json`](../schemas/1.3/member-usage-report.schema.json), described in
  [the command-line tool](cli.md#usages-dump-member)): the code that sets a field and that uses it, or the result of a method, without a check;
- the root path report, written by `dumpminer roots --json`
  ([`root-path-report.schema.json`](../schemas/1.3/root-path-report.schema.json), described in
  [the command-line tool](cli.md#roots-dump-address)), whose chains have the steps and signature of `object-path` evidence;
- the reproduce report, written by `dumpminer reproduce --json`
  ([`reproduce-report.schema.json`](../schemas/1.3/reproduce-report.schema.json), described in
  [the command-line tool](cli.md#reproduce-dump)): each of the program's own frames of an exception, its code tier, which arguments the dump holds, and what its rerun in the sandbox did;
- the results of the MCP server's tools (`schemas/1.3/mcp-*.schema.json`, described
  in [Serving AI agents over MCP](mcp.md#tools)), which reuse the report's types.

`dumpminer schema <name>` writes the schema of any of these documents for the
installed version. In .NET, `PublishedSchema` opens them.

## Changes

### 1.3

- What DumpMiner 2.3 writes. It only adds to 1.2: each property below is null in
  a document of version 1.2, which lacks it.
- An exception gives `faultingValue`: the expression that was null or zero at the
  statement that threw it, and where its value came from. DM0001 and DM0002 name
  the expression in their sentences.
- Exception evidence gives `runsFinally`: the `finally` block that the thread runs for
  the exception before the catch block that takes it. `caughtBy` gives `filterOffset`,
  and is given for clauses with a filter too.
- Evidence kind `value-comparison`, which DM0015 cites: how many other objects are
  without the value, and what sets them apart.
- Evidence kind `member-usage`, which DM0016 cites: the code that sets the field that
  had no value, and the code that uses it without a check.
- A rule run gives `notable`: a fact that a rule saw while it ruled its problem out
  and that the verdict repeats when nothing was found, such as what holds most of the
  live heap.
- What an async chain waits for has the kind `circle`: calls that await each other,
  which no chain listed before. Or `application-start`: calls that the start of a host
  waits for, and that wait for the host to have started, when nothing else can end the wait.
- An async call's wait has the verdict `unread-channel`, and a method's counts give
  `unreadChannel`: calls that wait to write to a full channel that nothing reads. They
  counted as `can-end` before.
- A module gives `timesLoaded`: how many assemblies the runtime loaded from its file.
- `rules[].reasonCode` can be `platform-not-supported`: the rule needs what DumpMiner
  reads in x64 dumps of Windows and Linux only.
- A new document: the member usage report of `dumpminer usages`.
- Schemas are published in `schemas/1.3/`. The files of 1.2 stay as DumpMiner
  2.2.0 released them.

### 1.2

- What DumpMiner 2.2 writes. It only adds to 1.1: each property below is null in
  a document of version 1.1, which lacks it.
- The async report lists the methods that .NET 11's runtime async suspended:
  their frames are of the new kind `runtime-async-method`, their rows under
  `methods` have an empty `stateMachineType`, and `counts` gives how many there
  are (`runtimeAsyncMethods`). A chain can wait for a `value-task-source`, the
  source of a `ValueTask` with no task behind it.
- A stack's frame can have the `ilOffsetNote` and `variablesNote` `async-wrapper`:
  it is the wrapper that .NET 11's runtime writes around an async method.
- Schemas are published in `schemas/1.2/`. The files of 1.1 stay as DumpMiner
  2.1.0 released them.

### 1.1

- What DumpMiner 2.1 writes. It only adds to 1.0: each property below is null in
  a document of version 1.0, which lacks it.
- An object's `header` gives `syncBlock`, the entry of the sync block table its
  index names, as `sync-blocks` lists it, and `stringChars`, what the runtime
  noted of a string's characters in bits 31-30 of the header word on .NET
  Framework and .NET Core up to 3.1. Its `layout` gives `alignedSize`, the bytes
  the object takes on the heap, and `element`, how each element of an array of
  structs lies.
- A sync block entry gives `pulsableThreads`, the threads in `Monitor.Wait` on
  the object as the sync block lists them (.NET 8 to 10), `hashCode`, the hash
  code it holds, and `hashCodeKnown`, whether DumpMiner can tell.
- A GC handle gives `slot`, where it lies in the runtime's handle table, and the
  handle report gives `segments`, the table's segments with the type of each
  block. Handle kinds gain `weak-interior-pointer`, which .NET 9 and later give
  the objects of a collectible assembly, and `cross-reference`, Android's Java
  interop handles of .NET 10.
- A finalizable object gives `part`, `slot` and `heap`, where the finalization
  queue holds it, `finalizerSuppressed`, and `order`, a ready object's place in
  the order the finalizer thread takes them. The finalizer queue report gives
  `queues`, each heap's queue as its parts lie in memory.
- A type of the runtime view gives `layout`, its method table byte by byte, and
  `struct`, how a struct's bytes lie in a box, an array and a field.
- Schemas are published in `schemas/1.1/`. The files of 1.0 stay as DumpMiner
  2.0.0 released them.

### 1.0

- The format of the last 0.2, which DumpMiner 2.0 writes, with
  `schemaVersion`, the schemas' `$id` and the changes below. From this version
  on, a minor version only adds.
- `largeObjectHeap` of an out-of-memory record is null when the runtime did not
  record the heap, which it records only with a failure to get memory (`failure`
  other than `none`); it used to be `false` then.
- An object's fields give `storedName`, the name metadata stores when it
  differs (such as `<Balance>k__BackingField`), and `typeMethodTable`, the
  method table of the field's declared type. A module gives `runtime`, what the
  runtime keeps of it as SOS `clrmodules -v` prints it. A GC handle gives
  `targetSize`, the size of its object. A type of the runtime view gives
  `attributeFlags`, its metadata's type attributes.
- An object's `header` gives `address`, where the object's bytes start: the
  pointer-sized slot in front of it that holds the header word. A `whatis` or
  memory meaning of the kind `inside-object` has a negative `offset` in that
  slot.
- An object gives `structs`, the fields that hold a struct inline whose fields
  it lists, each with the struct's type, method table, module and address, as
  SOS `dumpvc` takes them.
- The rule catalog gives each rule's `fact`: for a rule whose facts worth
  knowing (findings with role `info`) differ from the problem it looks for, such
  as an exception a thread caught, what such a finding is, what to do about it
  and when it can be wrong, in the Markdown of `whatToDo`; `null` for other
  rules.
- The memory report and the MCP server's `get_memory` give `nativeShare`: the
  native memory nothing else accounts for as a share of the process's private
  memory, as DM0200 measures both and its finding gives it; null when the report
  is partial.
- `counter` evidence gives `exactTitle`, each rule run `exactMessage`, and each
  argument of a finding's message `exactText`: the title, the sentence or the
  argument with each size it states to the byte, as SOS prints sizes
  (`84,320,000 bytes` for `80.4 MiB`), and otherwise the same; null when it
  states no size. The desktop app's expert view shows them.
- The `fault` of `fatal-error` evidence gives `cxxException`, `failFast` and
  `heapFailure`: what a C++ exception, a fail-fast or a damaged heap that ended
  the process is, for these Windows exceptions that code raises; null
  otherwise.
- Schemas are published in `schemas/1.0/`.

### 0.2

- Schemas are published per version, in `schemas/0.2/`, and each `$id` names
  its version.
- Each enum is open or closed, and the schemas mark open ones with
  `x-dumpminer-open`.
- Each finding gives `message.template`, the template its text was rendered
  from. The rule catalog lists every template of a rule in `messageTemplates`,
  which replaces `messageTemplate`.
- Each runtime in `dump` gives `version`, the product version the release is
  known by (such as `10.0.15`), and `fileVersion`, the runtime library's file
  version (such as `10.0.1526.53008`). `version` used to hold the file version,
  when the dump revealed it.
- `rules[].outcome` can be `inconclusive`, and `rules[].reasonCode` gives the cause
  of `skipped` and `inconclusive`. A `not-applicable` rule no longer means that
  the dump has no heap; that is now `inconclusive` with `heap-not-in-dump`.
- `rules[].reasonCode` can be `runtime-not-supported`: a rule that does not read
  the dump's runtime, as DM0007, DM0010 and DM0106 on .NET Framework, is
  `inconclusive`, so the report is `partial` and its verdict is never
  `no-findings`. They used to be `not-applicable`, which now always means that
  the problem cannot occur.
- `verdict.kind` is `inconclusive`, with no findings, when some rules could not
  decide; `status` is then `partial`. This includes a rule that `failed` or was
  `cancelled`, which used to allow `no-findings`.
- The rule catalog gives each rule's `heapAccess`, and `whatToDo` and
  `whenItCanBeWrong`: what to do about a finding of the rule and when it can be
  wrong, as the rule's documentation page says, in Markdown limited to
  paragraphs, bulleted lists and inline code, one line per paragraph and list
  item. They are `null` for a rule that has no page.
- `dump` gives `capturedAt`, when the dump was written, which only a Windows
  minidump's header records, and `entryAssembly`, the app the process runs: the
  file name of the program the runtime was started with, or of the one assembly
  with a managed entry point, which names the app also when the process is
  `dotnet`.
- A runtime's `errorCode` can be `no-managed-heap`: the DAC opened the runtime
  but found no managed heap in it. Such a runtime used to be `dac-load-failed`.
- Each runtime in `dump` gives `managedHeapCoverage`, `managedHeapWalkable` and
  `errorCode`. `dump` gives `symbolNotes`, and `dac` gives where the DAC came from
  (`source`) and how it was checked (`verification`). See
  [dump access](dump-access.md).
- Evidence kind `crash`.
- Evidence kind `fatal-error`, which DM0013 cites for a process that the runtime
  ended without an exception that code threw, with problem `fatal-error`.
- The stack report's `rootsNote` can be `no-frames`, for a thread on which the
  runtime's stack walk found no .NET frame.
- Evidence kind `async-calls`, which DM0010 cites for the calls it reports, in
  place of a `counter`.
- Subject kind `trace` and evidence kind `activity`: the distributed traces a
  finding's threads were working for.
- Each finding gives `notChecked`: the problems it could also be that its rule
  did not check, and why.
- Each finding gives `doubt`: what keeps its confidence below `high`, or `null`.
- A `found` rule can cite findings of rules that ran earlier in `findingIds`,
  with a `message`, instead of reporting the same thing again.
- `reasonCode` can be `memory-map-not-in-dump` or `memory-not-in-dump`, for a
  rule that reads the process's memory as a whole (DM0200), and the memory
  report joins the documents that share the version.
- The error report's `code` can be `unknown-handle` or `unknown-item`, which
  only the MCP server returns, or `engine-crashed`, `time-limit`,
  `resource-limit`, `unknown-object`, `unknown-method`, `unknown-type` or `unknown-thread`.
- `reasonCode` can be `image-not-found`, for a decompile or metadata report whose
  module has no image in the dump or on this machine.
- `rules[].reasonCode` can be `resource-limit`, on a `failed` rule that ran out
  of memory or stack space, which the verdict reports as a limit instead of a
  failure. The error report's `code` is `resource-limit` also when a command or
  call runs out of memory, where it used to be `internal-error`.
- A runtime's `errorCode` can be `dump-truncated`, for a dump file shorter than
  its headers describe, whose runtime is not opened, or
  `runtime-not-identified`, for a dump that records no build identity or symbol
  server key, which used to be `dac-not-found`. The error report's `code` can be
  `dump-truncated`, when even the headers are cut. See
  [dump access](dump-access.md#incomplete-and-other-files).
- `rules[].reasonCode` can be `time-limit` or `engine-crashed`, on `cancelled`
  and `failed` rules, and a cut-off analysis with no findings has verdict
  `inconclusive`. The command line and the MCP server then return the partial
  report where they used to hang, crash or fail: an MCP call that runs past the
  server's limit fails with `time-limit` instead of `cancelled`, and
  `analyze_dump` returns a partial report when the engine crashes instead of
  failing with `engine-crashed`.
- New documents: the diff report of `dumpminer diff`, the retained report of
  `dumpminer retained`, the thread report of `dumpminer threads`, the type report
  of `dumpminer types`, the object list of `dumpminer objects`, the object report of `dumpminer object`, the method report of `dumpminer method`, the decompile report of `dumpminer decompile`, the metadata report of `dumpminer metadata`, the root path
  report of `dumpminer roots`, the string report of `dumpminer strings`, the sync
  block report of `dumpminer sync-blocks`, the heap verification report of
  `dumpminer verify-heap`, the out-of-memory report of `dumpminer out-of-memory`,
  and the results of the MCP server's tools, `mcp-*.schema.json`.
- The type report counts dead objects, or all, one part of the heap, or each
  method table apart: its `thresholds` give `liveness`, `generation` and
  `byMethodTable`, each type its `methodTable` and `module` when listed by
  method table and its `live` and `dead` objects with `liveness` `all`, and the report `allObjects`, every object
  counted live, dead and as free space. The object list selects objects the
  same way and by `methodTable` and `maxBytes`, and each object says whether it
  is `live` (`null` where an object is read on its own). Each lock of the lock
  report gives its `state` as the runtime keeps it; in `lock-table` evidence it
  is `null`.
- `counter` evidence lists the objects it counts in `objects`.
- Root kind `multiple`: several roots keep an object alive and none of them
  alone does. Only the owners of a retained report use it; an `object-path`
  always starts at one root.
- Root kind `thread-static`: a `[ThreadStatic]` field, named like a static field
  (`Namespace.Type.Field`, with the type arguments of a generic type). The
  field holds one value per thread, and each value is a root of that name. On
  .NET 9 and later, objects that only such a field held were not counted as
  live before; on earlier runtimes they were, but credited to a GC handle to
  the runtime's storage array. A value whose field the dump does not tell, such
  as one of a static generic class, which has no object, is named
  `(unknown type).(unknown field)`.
- The `signature` of `object-path` evidence no longer includes fields, ignores
  build-specific parts of compiler-generated type names, and counts consecutive
  steps of one type once, so its values differ from 0.1.

### 0.1

First version.
