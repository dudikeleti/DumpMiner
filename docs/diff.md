# Comparing dumps

`dumpminer diff` compares dumps of one process, taken one after another, and
says which types of live objects grew. It is the tool for a process whose
memory keeps rising: a single dump shows what is in memory, a series of dumps
shows what keeps accumulating.

```shell
dumpminer diff app-1.dmp app-2.dmp app-3.dmp           # Markdown on standard output
dumpminer diff app-1.dmp app-2.dmp app-3.dmp --json    # the diff report as JSON
```

Give the dumps oldest first. Each one needs the managed heap: take them with
`dotnet-dump collect` (the default type, `Full`, or `--type Heap`),
`procdump -ma`, or `createdump`. A minidump does not hold the objects.

## What counts

Only live objects count: objects reachable from static fields, strong GC handles,
the finalization queue and thread stacks, found the same way the heap rules find
them. Garbage that the collector has not freed yet is not growth, however much of
it there is, so a process that allocates a lot between dumps but keeps nothing
shows no growth.

For each type, the diff counts the live objects and their bytes in every dump.
Types are matched across dumps by full name, so the comparison does not depend on
where objects sit in memory, which changes with every collection. Types of the
same name from different modules are counted together.

A type is **growing** when, from each dump to the next,

- its bytes rose by at least their share of `--min-bytes` (default 1 MiB), or
- its count rose by at least its share of `--min-count` (default 1,000).

The share is the threshold divided by the number of intervals, so with four
dumps a type must gain a third of a MiB, or 334 objects, in every interval, and
at least the whole threshold in all. With two dumps the share is the whole
threshold. The count rule catches a leak of small objects whose memory is mostly
in other types, such as an event subscriber that owns a buffer: the subscribers
gain few bytes, but thousands of objects.

Rising in every interval is what tells growth from warm-up. A cache that fills up
between the first two dumps and then stays full rose once and then stayed: with
three dumps it is not growing, with two it cannot be told apart from a leak.
Requiring the share in every interval, not just any rise, keeps it that way when
a few unrelated objects of the same type, such as a pooled buffer, come and go
between the last dumps. Take three or more dumps, some time apart; with two, the
verdict says so.

## The report

The verdict is one of:

| `verdict.kind` | Meaning |
|---|---|
| `growth` | At least one type grew. The text names the growing type that gained the most bytes, and what it gained. |
| `no-growth` | Every dump was compared and no type grew. The text gives the live heap of the first and the last dump. |
| `inconclusive` | No type grew among the dumps that could be compared, but a dump could not be, so growth is not ruled out. |

A dump is not compared when no .NET runtime in it can be opened
(`reasonCode` `no-runtime`), when a heap walk could miss objects in it, such as
a minidump or a dump written during a garbage collection (`heap-not-in-dump`),
or when the heap walk fails (`heap-walk-failed`). Its counts are `null`, its
`note` says why, the report's `status` is `partial`, and the exit code is 1. The
other dumps are still compared. `reasonCode` is an open enum: new values may be
added.

`unscannedStacks` counts the threads whose stacks are not in a dump; objects only
they hold were not counted, and the dump's `note` says so.

`sameProcess` is `false` when the dumps record different process IDs: they are
still compared, and the verdict warns that a change can then be a difference
between the processes. It is `null` when a dump records no process ID, which is
always the case for macOS core dumps.

`types.items` lists the types whose count or bytes changed: growing types first,
by bytes gained, then the other types by the size of the change, at most `--top`
of them (default 50; `0` lists all).
`types.total` is the number of changed types and `types.truncated` says whether
the list was cut. Each type gives its count and bytes in every dump, the change
from the first compared dump to the last, the trend of its bytes (`bytesTrend`)
and of its count (`countTrend`): `grew`, `shrank`, `unchanged` or `mixed`, and
whether it is `growing`. A trend of `grew` with `growing` false means the type
rose in every interval, but by less than the share of the thresholds.

The report shares `schemaVersion` and the conventions of the
[analysis report](analysis-report.md); its schema is
[`diff-report.schema.json`](../schemas/0.2/diff-report.schema.json)
(`dumpminer schema diff-report`). The trends are an open enum: new values may be
added. `verdict.kind` and `status` are closed.

## Limits

- The diff says which types grew, not yet who holds them. A leak of objects
  that each own a buffer shows the buffer type (`System.Byte[]`) first, and the
  leaked type further down. Growth by owner, the static field or the object that
  keeps the growth alive, comes with retained-size analysis.
- Each dump is opened and walked in turn, so a diff takes about as long as
  walking the heap of every dump. Only the counts are kept between dumps.
- A word on a thread's stack that happens to hold an object's address keeps that
  object live, as it does for the heap rules. This can add a few objects, never
  remove one.
