# Retained size and owners

`dumpminer retained <dump>` answers "what keeps this memory alive?": for each
root and for each *owner*, the bytes that would be freed if it let go. The JSON
report ([`retained-report.schema.json`](../schemas/1.3/retained-report.schema.json))
is the same document that agents and dump comparison read.

```shell
dumpminer retained app.dmp                    # Markdown: roots, then the owner tree
dumpminer retained app.dmp --json --top 0 --min-bytes 0
```

## What is measured

Only live objects count: those that a static field, a GC handle, the
finalization queue or a thread's stack keeps alive, found by the same heap walk
as the analysis rules. Thread stacks are scanned word by word, and a word that
points at an object can be left from earlier work, which the GC knows and a scan
does not. How such a stale word counts depends on the thread:

- A thread that waits in native code, as in most waits, sleeps and calls of the
  operating system: the runtime tells which words of its stack are references. Any
  other word counts only for an object that nothing else keeps alive. So it can keep
  an object alive in the report that the GC would collect, but it does not make an
  object that one field owns look shared.
- A thread that runs managed code or throws, and every thread of .NET Framework:
  each word counts as a reference. A stale one can make an object that one field owns
  look shared, so the field keeps less alive alone.
- A thread that runs no managed code, such as the background GC thread or a
  finalizer thread that waits for work: its stack is not scanned, since the garbage
  collector finds no references there
  ([`stack`](cli.md#stack-dump---thread-id)).

A heap dump that .NET 10 writes on Windows lacks what the runtime needs to tell the
references of code compiled at run time. What such a method may hold is read from its
part of the stack, and can include what it no longer uses. Where a static field or a GC
handle leads to such an object too, the thread's stack does not count as holding it here;
[`roots`](cli.md#roots-dump-address) lists it.

The heap becomes a graph: a virtual root, then one node per root (each static
field per application domain and each GC handle is a root of its own; each
thread's stack is one root, and so is the finalization queue), then one node per
live object, with an edge for each reference.

An object *dominates* another when every path from the virtual root to the other
passes through it. The *retained size* of an object or a root is the total size
of what it dominates, its own size included: exactly the bytes a collection
would free if nothing else referenced it. An object that two roots reach is
dominated by neither: no single root dominates it, and the report counts such
bytes as `sharedBytes`.

Dominators are computed with the Semi-NCA algorithm (Georgiadis, Tarjan and
Werneck, 2006). Most objects of a real heap have a single referrer and lead only
to such objects; these are left out of the computation and added to the object
they hang from, which gives the same result for a fraction of the memory. Tests
compare the result with two independent algorithms on 10,000 random graphs, and
with the iterative algorithm of Cooper, Harvey and Kennedy on every corpus dump
of up to a million live objects.

## Owners

Thousands of objects of one type held the same way are one problem, so the
dominator tree is grouped by path:

- an object that a root dominates starts the owner *(root, type)*;
- an object that no single root dominates starts *(several roots, type)*;
- any other object belongs to the owner of its dominator extended by its type,
  or to that owner itself when the types are the same, so a linked list is one
  owner at any length;
- owners 32 steps from their root keep everything below them.

An owner's `retainedBytes` are its own objects' bytes (`shallowBytes`) plus those
of the owners below it. Owners from different threads' stacks that hold the same
types are one owner, whose root has no name. Roots group by their name as a
signature reads it, so a static field of each application domain is one owner,
and so are the values of a `thread-static` field on every thread.

`steps[].field` is the field through which the previous step's object references
the step's first object; it is informational and can differ between dumps.

## Signatures

Each owner has a `signature`: 16 hex digits that are the same for the same
ownership in another dump of the same program, so that dumps can be compared
owner by owner. It is the first 8 bytes of a SHA-256 over:

- a version tag;
- the root's kind, and its name except for stacks and several roots;
- each step's type, with what varies between builds removed: the counters in
  compiler-generated names (`<>c__DisplayClass12_0` becomes
  `<>c__DisplayClass`, `<Run>d__4` becomes `<Run>d__`), generic arity markers,
  and assembly names in generic arguments written the reflection way.
  Consecutive steps of one type count once.

Fields and addresses are not part of it, so two fields of one object that hold
the same type are one owner. Signatures compare only between reports with the
same `owners.signatureVersion`, which changes whenever the signature of the same
path would. The `signature` of `object-path` evidence in the analysis report is
computed the same way.

## The report

| Property | Meaning |
|---|---|
| `status` | `complete` when the heap was measured and every runtime opened; `partial` when the heap of one runtime was measured but another runtime could not be opened (`dump.runtimes[].error` says why), or when a damaged dump lost part of the heap; `failed` when the heap was not measured. |
| `reasonCode` | Why the heap was not measured: `no-runtime` or `heap-not-in-dump` (a dump without the whole heap, such as a minidump, or one written during a garbage collection). `dump-damaged` with `partial`: the dump opened, but no object can be read in a part of its heap, as when the file was copied in part, so the numbers are too low and a holder can be missing. Null when all of the heap was measured. |
| `thresholds` | `top` (most roots and owners listed, 0 for all) and `minBytes`. |
| `heap` | `liveObjects`, `liveBytes`, `rootCount` and `sharedBytes`; null when the heap was not measured. Handles of the same kind to the same object count as one root. |
| `roots` | Roots that retain at least `minBytes`, largest first, then by kind and name: `kind`, `name`, `retainedBytes`. Names are not unique: a static field of each application domain, a `thread-static` field's value on each thread, and handles of the same kind to objects of the same type, share one. |
| `owners` | `signatureVersion`, and the owners that retain at least `minBytes`, largest first, then by signature: `signature`, `parent` (the signature one step up, or null), `root` {`kind`, `name`}, `steps` [{`type`, `field`}], `retainedBytes`, `shallowBytes`, `objectCount`. A parent comes before its children. A parent retains at least as much as each of its children, so an owner's parent is on the same page or an earlier one. |
| `timing` | `graphMs` (heap walk and reference graph), `dominatorsMs` (dominators, retained sizes and owners), `totalMs`, in milliseconds; `graphMs` and `dominatorsMs` are null when the heap was not measured. Not deterministic. |

`roots` and `owners` are [pages](cli.md#pages-of-a-list) of the whole list: `total`, `skip`, `truncated` and `items`. A root's `kind` is
never `multiple`: that kind appears only in an owner's `root`, and never in an
analysis report's `object-path`.

## Cost

The graph takes 12 bytes per live object and 4 per reference; the dominator
computation adds about 60 bytes per object that is not a dead end and 8 per
reference between such objects, which matters on a heap whose objects are
shared, such as a cache that a dictionary and a list both hold. An array of
64 MiB or more stays in the process's memory while it takes at most half of the
memory left: the lesser of what the .NET runtime can still allocate and what the
operating system has free within the limits of a container, less the open dump,
whose pages the measurement reads again and again from the operating system's
cache. Otherwise the array is a memory-mapped file in the temporary folder,
which the operating system can page out, deleted when the report is done. A dump
whose measurement needs more memory than the machine has free is then measured
instead of failing, at the cost of writing those arrays to disk. The space is
reserved up front, so a full disk fails the command with `resource-limit`
instead of crashing it. On a temporary folder held in memory, such as `tmpfs`,
mapping saves no memory.

Measured with `dumpminer retained` on Linux x64 (4 cores, 16 GB of memory), the
dump in the operating system's cache, counting the process's private memory, not
the dump's pages that the operating system caches, and the mapped files apart:

| Heap | Dump file | Live objects | Time | Private memory, peak | Mapped, peak |
|---|---:|---:|---:|---:|---:|
| Small objects, nearly all dead ends | 8.9 GB | 111.1 million | 26 s | 2.2 GB | 0 |
| A cache held by a dictionary and a linked list | 4.5 GB | 81.0 million | 32 s | 7.4 GB | 0 |
| The same, limited to 3 GB of memory, the dump not cached | 4.5 GB | 81.0 million | 52 s | 1.0 GB | 5.2 GB |

Most of the time is the heap walk, which takes longer when free memory is short
and the dump's pages are read from disk again. The work runs on one thread.

A heap of more than about 2.1 billion live objects, or with more than about 2.1
billion references between live objects, is not supported: the command fails
with `resource-limit`.
