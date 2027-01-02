# Comparing dumps

`dumpminer diff` compares dumps of one process, taken one after another, and
says which types of live objects grew and what keeps them alive. It is the tool
for a process whose memory keeps rising: a single dump shows what is in memory,
a series of dumps shows what keeps accumulating, and where.

```shell
dumpminer diff app-1.dmp app-2.dmp app-3.dmp           # Markdown on standard output
dumpminer diff app-1.dmp app-2.dmp app-3.dmp --json    # the diff report as JSON
```

Give the dumps oldest first. Each one needs the managed heap: take them with
`dotnet-dump collect` (the default type, `Full`, or `--type Heap`),
`procdump -ma`, or `createdump`. A minidump does not hold the objects.

## What counts

Only live objects count: objects reachable from static and thread-static fields,
strong GC handles, the finalization queue and thread stacks, found the same way
the heap rules find them. Garbage that the collector has not freed yet is not growth, however much of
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

Owners grow by the same rule (see [What keeps it alive](#what-keeps-it-alive)).

Rising in every interval is what tells growth from warm-up. A cache that fills up
between the first two dumps and then stays full rose once and then stayed: with
three dumps it is not growing, with two it cannot be told apart from a leak.
Requiring the share in every interval, not just any rise, keeps it that way when
a few unrelated objects of the same type, such as a pooled buffer, come and go
between the last dumps. Take three or more dumps, some time apart; with two, the
verdict says so.

## What keeps it alive

A growing type says what accumulates, not who keeps it. A leak of subscribers
that each own a buffer shows `System.Byte[]` first, the subscribers further
down, and neither names the event that holds them. So the diff also compares
**owners**, as the [retained report](retained-report.md) defines them: a root
(a static field, a GC handle, thread stacks, or several roots together) and the
chain of types by which it keeps objects alive. An owner keeps alive its own
objects and those of the owners below it. For each owner the diff takes the
objects it keeps alive and their bytes in every dump, and an owner is growing by
the same rule and thresholds as a type.

Owners are matched across dumps by their signature, which hashes the root and
the chain of types, never an address, so the same ownership has the same
signature in every dump of the program. An owner missing from a dump keeps
nothing alive there. The ownership of objects can change between dumps: when a
second root comes to reference objects that one static field held, several
roots keep them alive from then on, and they move to an owner rooted in
`multiple`.

The growth of an owner also shows in the owners above it, so a leak shows as a
**chain** of growing owners: a growing owner whose parent is not growing, its
top, and the growing owners below it, down to where the objects accumulate. The
verdict counts chains, not owners, and leads with the chain that gained the
most, before the type that grew the most: the owner is what a fix changes, while
that type is often only what the owner holds, such as byte arrays. It names the
chain's root, what it gained and what share of the live heap's growth that is,
then the types that grew on the chain in the chain's order, each with its gain,
then the chain whole, from its root down to its end, following from each owner
the growing owner below it that gained the most. When the objects the chain
gained are exactly those of the types that grew, each of which gained objects,
the verdict says so, so that its count is not read as a figure of its own. A
leak of subscribers that each own a buffer reads:

> The static field Feed.Changed kept more and more objects alive over the 3
> dumps compared: 16.1 MiB and 12,000 objects more, all of the live heap's
> growth. The 12,000 objects it gained are of the 3 types that grew, all on its
> chain of references: System.EventHandler (+4,000 objects, +218.8 KiB), Widget
> (+4,000 objects, +125.0 KiB) and System.Byte[] (+4,000 objects, +15.7 MiB).
> The chain, each holding the next: System.EventHandler >
> System.Delegate+Wrapper[] > System.EventHandler > Widget > System.Byte[].

When some of the types that grew are not on the chain, or more than four are,
the verdict says how many are on it and names the type that grew the most. A
chain of more than six steps shows its first step and its last four. When other
objects were freed while the chain grew, its gain can be more than the live heap
grew, and the verdict says that instead of a share.

Owners are sorted like types, and when two gained the same, the one with
fewer steps comes first, so an owner usually comes after those above it;
`parent` links them.

Measuring owners takes a second pass over each heap, to build its reference
graph and dominators. `--no-owners` compares types only. When the owners of a
dump cannot be measured, because the heap has more objects or references than the
graph can number or the temporary folder has no room for it, the dump's types are
still compared, its `note` says why, `owners` is `null`, and the exit code is 1.

## The report

The verdict is one of:

| `verdict.kind` | Meaning |
|---|---|
| `growth` | At least one type or owner grew. The text names the root of the chain of growing owners that gained the most bytes and what it gained, the types that grew on that chain (or the one that grew the most), and the chain from its root to its end. |
| `no-growth` | Every dump was compared and no type or owner grew. The text gives the live heap of the first and the last dump. |
| `inconclusive` | No type or owner grew among the dumps that could be compared, but a dump could not be, so growth is not ruled out. |

A dump is not compared when no .NET runtime in it can be opened
(`reasonCode` `no-runtime`), when a heap walk could miss objects in it, such as
a minidump or a dump written during a garbage collection (`heap-not-in-dump`),
when part of its heap is lost, as when the file was copied in part, so that its
counts would be too low (`dump-damaged`), or when the heap walk fails
(`heap-walk-failed`). Its counts are `null`, its `note` says why, the report's
`status` is `partial`, and the exit code is 1. The other dumps are still compared.
`reasonCode` is an open enum: new values may be added.

`unscannedStacks` counts the threads whose stacks are not in a dump; objects only
they hold were not counted, and the dump's `note` says so.

`sameProcess` is `false` when the dumps record different process IDs: they are
still compared, and the verdict warns that a change can then be a difference
between the processes. It is `null` when a dump records no process ID, which is
always the case for macOS core dumps.

`types.items` lists the types whose count or bytes changed: growing types first,
by bytes gained, then the other types by the size of the change, at most `--top`
of them (default 50; `0` lists all) after the first `--skip` (default 0).
`types.total` is the number of changed types, `types.skip` the number left out
before those listed, and `types.truncated` says whether changed types follow
those listed. Each type gives its count and bytes in every dump, the change
from the first compared dump to the last, the trend of its bytes (`bytesTrend`)
and of its count (`countTrend`): `grew`, `shrank`, `unchanged` or `mixed`, and
whether it is `growing`. A trend of `grew` with `growing` false means the type
rose in every interval, but by less than the share of the thresholds.

`owners` lists the owners whose objects changed, in the same shape and with the
same limit: each owner's `signature`, its `parent`'s signature (`null` at the
top; the parent itself is not listed when it did not change or is on another
page of the list), its `root` and `steps` as in the retained report, then
`counts` and `bytes` (what it keeps alive in every dump, 0 where it does not
occur), the deltas, the trends and `growing`. `bytes` is the retained report's
`retainedBytes`; `counts` also counts the objects of the owners below, unlike the
retained report's `objectCount`. `owners.signatureVersion` says how the
signatures were computed; signatures of two reports compare only when it is the
same. `owners` is `null` with `--no-owners`, when no dump was compared, or when
the owners of a compared dump could not be measured.

The report shares `schemaVersion` and the conventions of the
[analysis report](analysis-report.md); its schema is
[`diff-report.schema.json`](../schemas/1.3/diff-report.schema.json)
(`dumpminer schema diff-report`). The trends are an open enum: new values may be
added. `verdict.kind` and `status` are closed.

## Limits

- Each dump is opened and walked in turn, so a diff takes about as long as
  measuring the retained size of every dump (`dumpminer retained`), or walking
  its heap with `--no-owners`. Only the counts are kept between dumps.
- Owner signatures hash types, not fields, so two fields of one object that
  hold objects of the same type are one owner.
- A word on a thread's stack that happens to hold an object's address keeps that
  object live, as it does for the heap rules. This can add a few objects, never
  remove one. The stack of a thread that runs no managed code is not counted
  ([`stack`](cli.md#stack-dump---thread-id)).
