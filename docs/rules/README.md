# Analysis rules

Each rule checks for one kind of problem and has a stable ID: a published ID
always means the same check. Cheap rules (cost `stacks`) run before the rules
that walk the heap, so a first verdict is available early.

| ID | Rule | Problem | Cost | Heap access |
|---|---|---|---|---|
| [DM0001](DM0001.md) | Exception in flight | `exception-in-flight` | stacks | none |
| [DM0002](DM0002.md) | Unhandled exception | `unhandled-exception` | stacks | none |
| [DM0003](DM0003.md) | Deadlock | `deadlock` | stacks | objects |
| [DM0004](DM0004.md) | Lock contention | `lock-contention` | stacks | objects |
| [DM0005](DM0005.md) | Blocked finalizer | `blocked-finalizer` | stacks | objects |
| [DM0006](DM0006.md) | Sync over async | `sync-over-async` | stacks | none |
| [DM0007](DM0007.md) | Thread-pool starvation | `thread-pool-starvation` | stacks | objects |
| [DM0008](DM0008.md) | Excessive threads | `excessive-threads` | stacks | none |
| [DM0009](DM0009.md) | Unobserved task exception | `unobserved-task-exception` | heap | objects |
| [DM0010](DM0010.md) | Async hang | `async-hang` | heap | objects |
| [DM0011](DM0011.md) | High CPU | `high-cpu` | stacks | none |
| [DM0012](DM0012.md) | Exception storm | `exception-storm` | heap | objects |
| [DM0013](DM0013.md) | Fatal error | `fatal-error` | stacks | none |
| [DM0014](DM0014.md) | Invalid IL | `invalid-il` | heap | objects |
| [DM0015](DM0015.md) | Other objects without the value | `missing-value` | heap | objects |
| [DM0016](DM0016.md) | Code that sets and uses the value | `missing-value` | stacks | objects |
| [DM0100](DM0100.md) | Subscribers kept alive only by their subscriptions | `memory-leak` | heap | objects |
| [DM0101](DM0101.md) | Collection that only grows | `memory-growth` | heap | objects |
| [DM0102](DM0102.md) | Memory held by one root | `large-retention` | heap | objects |
| [DM0103](DM0103.md) | Finalization queue backlog | `finalizer-backlog` | stacks | objects |
| [DM0104](DM0104.md) | Fragmented large object heap | `loh-fragmentation` | heap | objects |
| [DM0105](DM0105.md) | Timer leak | `timer-leak` | heap | objects |
| [DM0106](DM0106.md) | HttpClient created per use | `http-client-misuse` | heap | objects |
| [DM0107](DM0107.md) | Memory cache without a size limit | `memory-growth` | heap | objects |
| [DM0108](DM0108.md) | Database context that tracks entities it is done with | `memory-growth` | heap | objects |
| [DM0109](DM0109.md) | Keys that share hash codes | `hash-collisions` | heap | objects |
| [DM0110](DM0110.md) | Backlog in a queue without a limit | `memory-growth` | heap | objects |
| [DM0200](DM0200.md) | Native memory outside the runtime | `native-memory` | stacks | objects |
| [DM0201](DM0201.md) | Same assembly loaded again and again | `repeated-assembly` | heap | objects |

IDs are grouped by what a rule reads: DM00xx threads, locks and exceptions,
DM01xx the managed heap, DM02xx the process's memory as a whole.

`dumpminer rules --json` lists the rules of the installed version, with each
page's "What to do" and "When it can be wrong" sections as `whatToDo` and
`whenItCanBeWrong`. A page whose rule reports facts worth knowing that are no
problem, such as an exception a thread caught, says what such a fact is, what
to do about it and when it can be wrong in the sections "When it is a fact worth
knowing", "What to do about the fact" and "When the fact can be wrong", which
the catalog gives as `fact`.

## What the rules miss

"No known problem was found" says what was checked, not that the process is
healthy. Each rule knows certain forms of its problem, and programs have others.

How many was measured for 2.3.0 with 96 small programs, written for this and not
used to develop any rule: 68 with one problem each and 28 with none. On their
.NET 10 dumps the rules

- named the problem and its place in 24 programs;
- reported it as another problem, or with other names, in 18;
- missed it in 26, most of all async calls that never complete (8 of 8) and
  memory that grows (7 of 10);
- reported a cause in 3 of the 28 programs without a problem. A mistake of the
  deadlock rule gave a fourth, and is corrected.

A miss is not always silence. In 20 of the 26 the verdict names a type or a method
that has to do with the problem, though it calls it no problem: it says [what holds most
of the heap](DM0102.md#memory-that-no-single-root-holds) and [which async calls
wait](DM0010.md#async-calls-that-wait-when-nothing-is-found), as it does for many healthy
programs too. When a program hangs or grows and the verdict names no cause, go on from
there: [`async`](../cli.md#async-dump) lists what every async call waits for,
[`retained`](../retained-report.md) what holds the memory, and [`diff`](../diff.md) what
grew between two dumps.

## Writing a rule

A rule implements `IRule`. Its `RuleDescriptor` gives a new ID, the one problem
it detects, its message templates, its cost, and its heap access: what it must
read before it can rule its problem out.

Each message argument is a value a viewer can link to its evidence, such as a
method, a thread or a type. When the sentence depends on what the rule found,
declare another template in `OtherMessageFormats` and pass it to
`CreateFinding`, instead of putting a clause into an argument.

- `none`: runtime state, thread stacks and the exception each thread is
  throwing, which the runtime writes even into mini and triage dumps.
- `objects`: which objects exist, their types, sizes and references, and the
  fields of objects that hold references.
- `contents`: also string text and the elements of arrays of values.

When the dump lacks what the heap access needs, the runner turns the rule's
`RuledOut` into `inconclusive`, so a rule cannot report a clean result from a
dump that cannot show one. A rule whose findings rest on counts or sizes must
also not report them from part of the heap: it returns
`context.HeapShortfall(HeapAccess.Objects)` first when that is not null.

Document the rule in `docs/rules/<ID>.md` with the sections of the other pages.
Its "What to do" and "When it can be wrong" sections reach every viewer through
the rule catalog, so they use only paragraphs, bulleted lists and inline code;
the tests reject anything else.
