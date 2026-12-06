# Memory composition

`dumpminer memory <dump>` shows where the dumped process's memory goes: the
managed heap, the runtime's own heaps, thread stacks, loaded images, mapped
files, and native memory that none of these accounts for. Each byte is counted
in one category only, so the categories add up to the total.

```shell
dumpminer memory app.dmp                    # Markdown table on standard output
dumpminer memory app.dmp --json             # the memory report as JSON
dumpminer memory app.dmp --no-free-space    # skip the heap walk on a large heap
```

It takes the same DAC and symbol options as `analyze`. The exit code is 0 when
every category was measured, and 1 when the dump lacks what some categories
need (`status` is then `partial` and `reasonCode` says why).

## What is counted

The total is the memory the dump describes as committed: memory the process can
use, backed by physical memory, the page file or a file. Reserved address space
that nothing backs is not counted, but `totals.reservedBytes` gives it where the
dump records it (Windows). `totals.privateBytes` is the committed memory that is
not an image or a mapped file.

Categories claim memory in a fixed order, from the one that knows its memory
most precisely to the least. A category takes only addresses that are committed
and that no earlier category took:

| Category | What it holds | Where its addresses come from |
|---|---|---|
| `managed-heap` | The GC's memory: `gen0`, `gen1`, `gen2`, `large-object-heap`, `pinned-object-heap`, `frozen-objects` (the object space of each), `committed-unused` (committed past the last object of a segment or region), `free-regions` (regions the GC keeps for reuse), `bookkeeping` (card tables, mark arrays) and `handles` (the handle table) | The runtime's segments and native heaps, read through the DAC |
| `runtime` | `loader-heaps` (type and method data), `code` (JIT-compiled code), `stubs` (precode, dispatch and other stubs) and `other-runtime-heaps` | The runtime's native heaps |
| `stacks` | The stack of every thread in the dump, managed or not; `count` is the number of threads | Each thread's stack pointer, and the region that holds it |
| `images` | `managed-images` and `native-images`: executable files mapped into the process; `count` is the number of modules | Windows: image regions. Linux: the files of native modules and of the runtime's assemblies. macOS: the module list |
| `mapped-files` | Other mapped files and shared memory | Windows: mapped regions. Linux: the core's list of mapped files |
| `native-unclaimed` | Everything else: memory native code allocated, such as with `malloc`, `HeapAlloc`, `NativeMemory.Alloc` or `Marshal.AllocHGlobal`, and the runtime's own allocations from the C runtime | What is left |

The managed heap's object spaces also give `freeBytes`, the free space between
objects, which needs a walk of the heap; `--no-free-space` skips it and leaves
`freeBytes` null.

[DM0200](rules/DM0200.md) reports `native-unclaimed` when it is large: a native
memory leak, or a native cache, shows up there while the managed heap stays
small.

## Where the map of memory comes from

| Dump | Committed memory | Notes |
|---|---|---|
| Windows minidump with the memory information list (`dotnet-dump collect --type Heap` or `Full`, or any dump written with `MiniDumpWithFullMemoryInfo`) | Every `MEM_COMMIT` region, with its type (`MEM_PRIVATE`, `MEM_IMAGE`, `MEM_MAPPED`) | `processCounters` gives the process's own counters when the dump records them |
| Linux core written with the heap (`createdump`, `dotnet-dump collect --type Heap` or `Full`, the kernel) | Every loaded segment with any access, and every mapped file | Each stack ends at the thread's control block, which the C library puts at the top of the stack's mapping |
| macOS core written with the heap | Every segment with any access, and the loaded images | |

A dump that does not describe the address space cannot be measured whole:

- A Windows minidump written without the memory information list, such as
  `dotnet-dump collect --type Mini` or `Triage`, holds only the memory it saved:
  `reasonCode` is `memory-map-not-in-dump`.
- A Linux or macOS dump written without the heap, such as
  `dotnet-dump collect --type Mini` or `Triage`, leaves out the process's
  private memory: `reasonCode` is `memory-not-in-dump`.

In both cases the totals and most categories are null, because the dump cannot
tell them. The generations of the managed heap and its committed-unused space
still have sizes, from the GC's own records. When no runtime can be opened,
`reasonCode` is `no-runtime`: the totals, stacks, images and mapped files are
known, and the managed heap, the runtime and `native-unclaimed` are null.

## How exact it is

On every dump the corpus generator writes with the heap on Linux, the committed
total is within 0.05% of the accessible mappings `/proc/<pid>/maps` listed for
the process when it was dumped; the kernel's `[vvar]` and `[vsyscall]` pages,
which no core holds, make the difference. CI checks each corpus dump against the
operating system's counters on Linux, Windows and macOS.

Known limits:

- On Linux, the runtime maps its executable memory a second time, writable,
  for the JIT to write to (W^X). A core does not name those views, so they
  count as `native-unclaimed`, about 3 MiB in a small process.
- The runtime's own allocations from the C runtime count as
  `native-unclaimed`.
- Committed is not resident. Linux cores hold each thread's whole stack
  mapping, 8 MiB by default, though a thread touches a few pages of it; Windows
  commits a stack only as it grows. No dump records which pages are in physical
  memory, except the working set a Windows dump records for the whole process
  (`totals.residentBytes`).
- macOS cores leave out memory a process never touched, so on macOS the total
  counts touched memory.
- On Linux and macOS, a core can merge a stack's mapping with writable memory
  right above it. On x64 Linux the stack ends at the thread's control block;
  elsewhere the merged memory counts as the stack's.

## The JSON document

`--json` writes a memory report
([`memory-report.schema.json`](../schemas/0.2/memory-report.schema.json)). It
shares the analysis report's `schemaVersion`, `tool` and `dump` properties
(left out below) and its [versioning rules](analysis-report.md#versioning). This
one is from the corpus's `native-memory-leak` dump on Linux.

```json
{
  "schemaVersion": "0.2",
  "status": "complete",
  "reasonCode": null,
  "note": null,
  "source": "elf-core",
  "totals": { "committedBytes": 389566464, "privateBytes": 327516160, "reservedBytes": null, "residentBytes": null },
  "processCounters": null,
  "categories": [
    { "category": "native-unclaimed", "bytes": 272990208, "count": null, "freeBytes": null, "children": [] },
    { "category": "images", "bytes": 61812736, "count": null, "freeBytes": null, "children": [ "..." ] },
    { "category": "stacks", "bytes": 50475008, "count": 7, "freeBytes": null, "children": [] },
    "..."
  ],
  "timing": { "totalMs": 64, "heapWalkMs": 12 }
}
```

`categories` lists the top-level categories, largest first; each has its
subcategories in `children`. `bytes` is null when the dump cannot tell it.
